using System.Data;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using AiOpenCloseApi.Models;
using System.Text.Json;

namespace AiOpenCloseApi.Services
{
    public sealed class AiOpenCloseService
    {
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;

        public AiOpenCloseService(IConfiguration configuration)
        {
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

            _connectionString = _configuration.GetConnectionString("VC")
                ?? throw new InvalidOperationException("ConnectionStrings:VC is missing.");
        }

        public async Task<UpdateInventoryStatusResponse> ApplyAsync(
            UpdateInventoryStatusRequest request,
            CancellationToken cancellationToken)
        {
            var requestId = Guid.NewGuid();

            var rawRequest = JsonSerializer.Serialize(
                request,
                new JsonSerializerOptions
                {
                    WriteIndented = false
                });

            var response = new UpdateInventoryStatusResponse
            {
                RequestId = requestId,
                HotelId = request.HotelId,
                Subject = request.Subject
            };

            if (request.HotelId <= 0)
            {
                response.Summary.Skipped++;
                response.Warnings.Add("HotelId is required.");
                return response;
            }

            if (request.RoomStatus == null || request.RoomStatus.Count == 0)
            {
                response.Summary.Skipped++;
                response.Warnings.Add("RoomStatus must not be empty.");
                return response;
            }

            await using var conn = new SqlConnection(_connectionString);

            try
            {
                await conn.OpenAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Cannot open database connection. Type={ex.GetType().FullName}, Message={ex.Message}",
                    ex);
            }

            var hotelExists = await HotelExistsAsync(conn, request.HotelId, cancellationToken);
            if (!hotelExists)
            {
                response.Summary.Skipped++;
                response.Warnings.Add($"HotelId={request.HotelId} does not exist in M_Hotel.");
                return response;
            }

            var hotelMarkets = await GetHotelMarketsAsync(conn, request.HotelId, cancellationToken);

            if (hotelMarkets.Count == 0)
            {
                response.Summary.Skipped++;
                response.Warnings.Add($"No market found for HotelId={request.HotelId} from M_HotelEmployee.");
                return response;
            }

            var validCodeMarkets = hotelMarkets
                .Where(x => !string.IsNullOrWhiteSpace(x.MarketCode))
                .ToList();

            var nullCodeMarkets = hotelMarkets
                .Where(x => string.IsNullOrWhiteSpace(x.MarketCode))
                .ToList();

            foreach (var market in nullCodeMarkets)
            {
                response.Warnings.Add(
                    $"MarketXid={market.MarketXid}, Market='{market.MarketName}' has NULL Code and was skipped.");
            }

            if (validCodeMarkets.Count == 0)
            {
                response.Summary.Skipped++;
                response.Warnings.Add(
                    $"HotelId={request.HotelId} has markets, but all markets have NULL Code. Nothing was updated.");
                return response;
            }

            var roomMarketMap = await GetRoomMarketMapAsync(
                conn,
                request.HotelId,
                validCodeMarkets,
                cancellationToken);

            if (roomMarketMap.Count == 0)
            {
                response.Summary.Skipped++;
                response.Warnings.Add(
                    $"No valid room-market mapping found for HotelId={request.HotelId}.");
                return response;
            }

            var operationBuild = BuildOperations(
                request,
                roomMarketMap,
                response);

            if (operationBuild.FinalOperations.Count == 0)
            {
                response.Summary.Skipped++;
                response.Warnings.Add("No valid operation to apply.");
                return response;
            }

            response.Summary.Overridden = operationBuild.OverriddenCount;

            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(cancellationToken);

            try
            {
                var companyXid = _configuration.GetValue("AiOpenClose:DefaultCompanyXid", 2);
                var apiUserXid = _configuration.GetValue("AiOpenClose:ApiUserXid", 1301);
                var apiUserName = _configuration["AiOpenClose:ApiUserName"] ?? "api.ai-open-close";
                var sourceType = _configuration["AiOpenClose:SourceType"] ?? "API";
                var sourceRef = _configuration["AiOpenClose:SourceRef"] ?? "AI_OPEN_CLOSE";
                var bookingAcross = _configuration["AiOpenClose:DefaultBookingAcross"] ?? "N";
                var validOn = _configuration["AiOpenClose:DefaultValidOn"] ?? "YYYYYYY";

                foreach (var op in operationBuild.FinalOperations.OrderBy(x => x.Sequence))
                {
                    var reason = ResolveReason(op.Reason, request.Subject);

                    var upsert = await UpsertHotelOpenCloseAsync(
                        conn,
                        tx,
                        requestId,
                        request.HotelId,
                        op.RoomId,
                        op.Market.MarketXid,
                        op.OpenClose,
                        op.Date,
                        reason,
                        companyXid,
                        apiUserXid,
                        sourceType,
                        sourceRef,
                        bookingAcross,
                        validOn,
                        cancellationToken);

                    var manualWarning = upsert.WasManualOverridden
                        ? $"Existing manual record was overridden by API. " +
                          $"OldOpenClose={upsert.OldOpenClose}, NewOpenClose={op.OpenClose}, " +
                          $"OldLastEditByXid={upsert.OldLastEditByXid}."
                        : null;

                    var dateResult = new OpenCloseDateResult
                    {
                        Date = op.Date.ToString("yyyy-MM-dd"),
                        MarketXid = op.Market.MarketXid,
                        MarketCode = op.Market.MarketCode,
                        MarketName = op.Market.MarketName,
                        OpenClose = op.OpenClose,
                        Status = upsert.Inserted ? "INSERTED" : "UPDATED",
                        HotelOpenClosePid = upsert.Pid,
                        WasManualOverridden = upsert.WasManualOverridden,
                        Warning = manualWarning,
                        Message = upsert.Inserted
                            ? "Inserted M_HotelOpenClose successfully."
                            : upsert.WasManualOverridden
                                ? "Updated M_HotelOpenClose successfully. Manual record was overridden."
                                : "Updated M_HotelOpenClose successfully."
                    };

                    if (upsert.WasManualOverridden && manualWarning != null)
                    {
                        response.Summary.ManualOverridden++;
                        op.Result.Warnings.Add(manualWarning);
                        response.Warnings.Add(manualWarning);
                    }

                    op.Result.DateResults.Add(dateResult);

                    //ghi log sau upsert
                    await InsertOpenCloseLogAsync(
                        conn,
                        tx,
                        requestId,
                        request.HotelId,
                        op.RoomId,
                        op.Market.MarketXid,
                        op.Date,
                        upsert.Pid,
                        upsert.OldOpenClose,
                        op.OpenClose,
                        upsert.OldSourceType,
                        sourceType,
                        upsert.OldLastEditByXid,
                        apiUserXid,
                        upsert.WasManualOverridden,
                        dateResult.Status,
                        dateResult.Message,
                        request.Subject,
                        op.DocRoomName,
                        op.RoomName,
                        rawRequest,
                        apiUserName,
                        cancellationToken);

                    if (upsert.Inserted)
                    {
                        response.Summary.Inserted++;
                    }
                    else
                    {
                        response.Summary.Updated++;
                    }

                    response.Summary.ProcessedOperations++;
                }

                foreach (var result in response.RoomStatus)
                {
                    if (result.DateResults.Count > 0)
                    {
                        var inserted = result.DateResults.Count(x => x.Status == "INSERTED");
                        var updated = result.DateResults.Count(x => x.Status == "UPDATED");

                        result.UpdateStatus =
                            $"Processed {result.DateResults.Count} operation(s): inserted {inserted}, updated {updated}.";
                    }
                    else if (string.IsNullOrWhiteSpace(result.UpdateStatus))
                    {
                        result.UpdateStatus = "No operation was processed.";
                    }
                }

                await tx.CommitAsync(cancellationToken);

                return response;
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken);
                throw;
            }
        }

        private OperationBuildResult BuildOperations(
            UpdateInventoryStatusRequest request,
            Dictionary<int, List<MarketInfo>> roomMarketMap,
            UpdateInventoryStatusResponse response)
        {
            var finalOps = new Dictionary<string, OpenCloseOperation>(StringComparer.OrdinalIgnoreCase);
            var overriddenCount = 0;
            var sequence = 0;

            for (var itemIndex = 0; itemIndex < request.RoomStatus.Count; itemIndex++)
            {
                var item = request.RoomStatus[itemIndex];

                if (!TryMapStatus(item.Status, out var openClose))
                {
                    response.Summary.Skipped++;

                    response.RoomStatus.Add(new RoomStatusResult
                    {
                        RoomId = null,
                        RoomName = null,
                        DocRoomName = item.DocRoomName,
                        Status = item.Status,
                        OpenClose = "",
                        ApplyDate = item.ApplyDate ?? new List<string>(),
                        UpdateStatus = $"Invalid Status='{item.Status}'. Expected C/O/CLOSE/OPEN."
                    });

                    continue;
                }

                var mappedRooms = (item.HotelMap ?? new List<HotelMap>())
                    .Where(x => x.RoomId.HasValue)
                    .ToList();

                if (mappedRooms.Count == 0)
                {
                    response.Summary.Skipped++;

                    response.RoomStatus.Add(new RoomStatusResult
                    {
                        RoomId = null,
                        RoomName = null,
                        DocRoomName = item.DocRoomName,
                        Status = item.Status,
                        OpenClose = openClose,
                        ApplyDate = item.ApplyDate ?? new List<string>(),
                        UpdateStatus = "HotelMap does not contain any valid RoomId."
                    });

                    continue;
                }

                foreach (var mappedRoom in mappedRooms)
                {
                    var roomId = mappedRoom.RoomId!.Value;

                    var result = new RoomStatusResult
                    {
                        RoomId = roomId,
                        RoomName = mappedRoom.RoomName,
                        DocRoomName = item.DocRoomName,
                        Status = item.Status,
                        OpenClose = openClose,
                        ApplyDate = item.ApplyDate ?? new List<string>()
                    };

                    response.RoomStatus.Add(result);

                    if (!roomMarketMap.TryGetValue(roomId, out var marketsForRoom) ||
                        marketsForRoom.Count == 0)
                    {
                        response.Summary.Skipped++;

                        result.UpdateStatus =
                            $"RoomId={roomId} is not valid for any non-null-code market of HotelId={request.HotelId}.";

                        result.Warnings.Add(
                            $"RoomId={roomId} was skipped because no hotel-market-room mapping was found.");

                        continue;
                    }

                    foreach (var dateText in item.ApplyDate ?? new List<string>())
                    {
                        if (!DateTime.TryParseExact(
                                dateText,
                                "yyyy-MM-dd",
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.None,
                                out var applyDate))
                        {
                            response.Summary.Skipped++;

                            result.Warnings.Add(
                                $"ApplyDate='{dateText}' is invalid. Expected yyyy-MM-dd.");

                            continue;
                        }

                        applyDate = applyDate.Date;

                        foreach (var market in marketsForRoom)
                        {
                            sequence++;

                            var op = new OpenCloseOperation
                            {
                                Sequence = sequence,
                                RoomId = roomId,
                                RoomName = mappedRoom.RoomName,
                                DocRoomName = item.DocRoomName,
                                OpenClose = openClose,
                                OriginalStatus = item.Status,
                                Date = applyDate,
                                Market = market,
                                Reason = request.Subject,
                                Result = result
                            };

                            var key = BuildOperationKey(
                                request.HotelId,
                                roomId,
                                market.MarketXid,
                                applyDate);

                            if (finalOps.TryGetValue(key, out var existing))
                            {
                                overriddenCount++;

                                var warning =
                                    $"Duplicate operation: RoomId={roomId}, Date={applyDate:yyyy-MM-dd}, " +
                                    $"MarketXid={market.MarketXid}. Previous status {existing.OpenClose} " +
                                    $"was overridden by later status {op.OpenClose}.";

                                existing.Result.Warnings.Add(warning);
                                op.Result.Warnings.Add(warning);
                                response.Warnings.Add(warning);
                            }

                            finalOps[key] = op;
                        }
                    }
                }
            }

            return new OperationBuildResult
            {
                FinalOperations = finalOps.Values.ToList(),
                OverriddenCount = overriddenCount
            };
        }

        private async Task<bool> HotelExistsAsync(
            SqlConnection conn,
            int hotelId,
            CancellationToken cancellationToken)
        {
            const string sql = @"
SELECT TOP 1 1
FROM M_Hotel
WHERE Pid = @HotelId;
";

            await using var cmd = new SqlCommand(sql, conn);
            AddParam(cmd, "@HotelId", hotelId);

            var result = await cmd.ExecuteScalarAsync(cancellationToken);

            return result != null && result != DBNull.Value;
        }

        private async Task<List<MarketInfo>> GetHotelMarketsAsync(
            SqlConnection conn,
            int hotelId,
            CancellationToken cancellationToken)
        {
            const string sql = @"
SELECT DISTINCT
    HM.Pid AS MarketXid,
    HM.Market AS MarketName,
    HM.Code AS MarketCode
FROM M_HotelEmployee HE
JOIN M_HLMarket HM ON HM.Pid = HE.HLMarketXid
WHERE HE.HotelXid = @HotelId
  AND HE.HLMarketXid IS NOT NULL
ORDER BY HM.Pid;
";

            var result = new List<MarketInfo>();

            await using var cmd = new SqlCommand(sql, conn);
            AddParam(cmd, "@HotelId", hotelId);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new MarketInfo
                {
                    MarketXid = GetInt(reader, "MarketXid"),
                    MarketName = GetString(reader, "MarketName"),
                    MarketCode = GetString(reader, "MarketCode")
                });
            }

            return result;
        }

        private async Task<Dictionary<int, List<MarketInfo>>> GetRoomMarketMapAsync(
            SqlConnection conn,
            int hotelId,
            List<MarketInfo> validCodeMarkets,
            CancellationToken cancellationToken)
        {
            var marketCodeLookup = validCodeMarkets
                .Where(x => !string.IsNullOrWhiteSpace(x.MarketCode))
                .GroupBy(x => x.MarketCode!.Trim().ToUpperInvariant())
                .ToDictionary(
                    g => g.Key,
                    g => g.First(),
                    StringComparer.OrdinalIgnoreCase);

            var marketCodeSqlList = string.Join(
                ", ",
                marketCodeLookup.Keys.Select(x => $"'{EscapeSqlLiteral(x)}'"));

            if (string.IsNullOrWhiteSpace(marketCodeSqlList))
            {
                return new Dictionary<int, List<MarketInfo>>();
            }

            var sql = $@"
;WITH Base AS (
    SELECT
        H.Hotel,
        RT.Pid,
        RT.RoomType,
        HRT.InternalCode,
        H.HotelLink,
        H.B2B,
        H.SiteMinderYN,
        HOL.Code AS HolidayCode
    FROM M_HotelRoomType           HRT
    JOIN M_Hotel                   H   ON H.Pid  = HRT.HotelXid
    JOIN M_HolidayContracts        HC  ON HC.EntityWithXid = H.Pid
    JOIN M_Holidays                HOL ON HOL.Pid = HC.EntityXid
    JOIN M_HolidayContractDates    HCD ON HCD.HolidayContractXid = HC.Pid
    JOIN M_HolidayContractsRates   HCR ON HCR.HolidayContractDateXid = HCD.Pid
    JOIN M_RoomType                RT  ON RT.Pid = HCR.RoomTypeXid AND RT.Pid = HRT.RoomTypeXid
    WHERE HRT.HotelXid = @HotelId
      AND (H.HotelLink = 1 AND ISNULL(HRT.InternalCode,'') <> '')
      AND (
            CONVERT(varchar(8), HRT.FromDate, 112) >= '20150101'
            OR CONVERT(varchar(8), HRT.ToDate, 112) >= '20150101'
          )
      AND EXISTS (
            SELECT 1
            FROM M_HotelRoomOccupancyMaxPax
            WHERE RoomTypeXid = HRT.RoomTypeXid
          )
),
Keyed AS (
    SELECT
        B.Hotel,
        B.Pid,
        B.RoomType,
        B.InternalCode,
        B.HotelLink,
        B.B2B,
        B.SiteMinderYN,
        UPPER(LTRIM(RTRIM(
            CASE
                WHEN CHARINDEX('(', B.HolidayCode) > 0
                     AND CHARINDEX(')', B.HolidayCode, CHARINDEX('(', B.HolidayCode) + 1) > 0
                    THEN SUBSTRING(
                            B.HolidayCode,
                            CHARINDEX('(', B.HolidayCode) + 1,
                            CHARINDEX(')', B.HolidayCode, CHARINDEX('(', B.HolidayCode) + 1)
                                - CHARINDEX('(', B.HolidayCode) - 1
                         )
                WHEN CHARINDEX('-', B.HolidayCode) > 0
                    THEN RIGHT(
                            B.HolidayCode,
                            CHARINDEX('-', REVERSE(B.HolidayCode)) - 1
                         )
                ELSE NULL
            END
        ))) AS HolidayKey
    FROM Base B
),
Codes AS (
    SELECT DISTINCT
        Hotel,
        Pid,
        RoomType,
        InternalCode,
        HotelLink,
        B2B,
        SiteMinderYN,
        HolidayKey
    FROM Keyed
    WHERE HolidayKey IS NOT NULL
      AND HolidayKey IN ({marketCodeSqlList})
),
G AS (
    SELECT
        Hotel,
        Pid,
        RoomType,
        MAX(InternalCode) AS InternalCode,
        MAX(CAST(HotelLink AS TINYINT)) AS HotelLink,
        MAX(CAST(B2B AS TINYINT)) AS B2B,
        MAX(CAST(SiteMinderYN AS TINYINT)) AS SiteMinderYN,
        COUNT(DISTINCT HolidayKey) AS HolidayKeyCount
    FROM Codes
    GROUP BY Hotel, Pid, RoomType
)
SELECT
    G.Hotel,
    G.Pid,
    G.RoomType,
    G.InternalCode,
    G.HotelLink,
    G.B2B,
    G.SiteMinderYN,
    STUFF((
        SELECT ', ' + D.HolidayKey
        FROM (
            SELECT DISTINCT HolidayKey
            FROM Codes C2
            WHERE C2.Hotel = G.Hotel
              AND C2.Pid = G.Pid
              AND C2.RoomType = G.RoomType
        ) D
        ORDER BY CASE D.HolidayKey
                    WHEN 'TFD' THEN 1
                    WHEN 'HLW' THEN 2
                    WHEN 'ALG' THEN 3
                    ELSE 4
                 END
        FOR XML PATH(''), TYPE
    ).value('.', 'nvarchar(max)'), 1, 2, '') AS HolidayKey,
    G.HolidayKeyCount
FROM G
ORDER BY G.RoomType;
";

            var result = new Dictionary<int, List<MarketInfo>>();

            await using var cmd = new SqlCommand(sql, conn);
            AddParam(cmd, "@HotelId", hotelId);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                var roomTypeXid = GetInt(reader, "Pid");
                var holidayKeyRaw = GetString(reader, "HolidayKey") ?? "";

                var holidayKeys = holidayKeyRaw
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(x => x.Trim().ToUpperInvariant())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var holidayKey in holidayKeys)
                {
                    if (!marketCodeLookup.TryGetValue(holidayKey, out var market))
                    {
                        continue;
                    }

                    if (!result.TryGetValue(roomTypeXid, out var markets))
                    {
                        markets = new List<MarketInfo>();
                        result[roomTypeXid] = markets;
                    }

                    if (!markets.Any(x => x.MarketXid == market.MarketXid))
                    {
                        markets.Add(market);
                    }
                }
            }

            return result;
        }

        private async Task<UpsertOpenCloseResult> UpsertHotelOpenCloseAsync(
            SqlConnection conn,
            SqlTransaction tx,
            Guid requestId,
            int hotelXid,
            int roomTypeXid,
            int marketXid,
            string openClose,
            DateTime date,
            string reason,
            int companyXid,
            int apiUserXid,
            string sourceType,
            string sourceRef,
            string bookingAcross,
            string validOn,
            CancellationToken cancellationToken)
        {
            const string sql = @"
            DECLARE @ExistingPid int;
            DECLARE @OldOpenClose char(1);
            DECLARE @OldSourceType varchar(20);
            DECLARE @OldLastEditByXid int;
            DECLARE @WasManualOverridden bit = 0;

            SELECT TOP 1
                @ExistingPid = Pid,
                @OldOpenClose = OpenClose,
                @OldSourceType = SourceType,
                @OldLastEditByXid = LastEditByXid
            FROM M_HotelOpenClose WITH (UPDLOCK, HOLDLOCK)
            WHERE HotelXid = @HotelXid
              AND RoomTypeXid = @RoomTypeXid
              AND MarketXid = @MarketXid
              AND CAST(FromDate AS date) = CAST(@Date AS date)
              AND CAST(ToDate AS date) = CAST(@Date AS date)
              AND ISNULL(RateCode, '') = ISNULL(@RateCode, '');

            IF @ExistingPid IS NOT NULL
            BEGIN
                IF (
                    ISNULL(@OldSourceType, '') <> @SourceType
                    OR ISNULL(@OldLastEditByXid, -1) <> @ApiUserXid
                )
                BEGIN
                    SET @WasManualOverridden = 1;
                END

                UPDATE M_HotelOpenClose
                SET
                    OpenClose = @OpenClose,
                    FromDate = @Date,
                    ToDate = @Date,
                    BookingAcross = @BookingAcross,
                    BookingFromDate = @Date,
                    BookingToDate = @Date,
                    CheckinValidOn = @ValidOn,
                    MustIncludeValidOn = @ValidOn,
                    Reason = @Reason,
                    LastEdit = GETDATE(),
                    LastEditByXid = @ApiUserXid,
                    CompanyXid = @CompanyXid,
                    MarketXid = @MarketXid,
                    SourceType = @SourceType,
                    SourceRef = @SourceRef,
                    ApiRequestId = @ApiRequestId
                WHERE Pid = @ExistingPid;

                SELECT
                    @ExistingPid AS Pid,
                    CAST(0 AS bit) AS Inserted,
                    @OldOpenClose AS OldOpenClose,
                    @OldSourceType AS OldSourceType,
                    @OldLastEditByXid AS OldLastEditByXid,
                    @WasManualOverridden AS WasManualOverridden;
            END
            ELSE
            BEGIN
                INSERT INTO M_HotelOpenClose
                (
                    HotelXid,
                    OpenClose,
                    FromDate,
                    ToDate,
                    BookingAcross,
                    NotesXid,
                    LastEdit,
                    LastEditByXid,
                    CompanyXid,
                    TradeFairTypeXid,
                    BookingFromDate,
                    BookingToDate,
                    CheckinValidOn,
                    MustIncludeValidOn,
                    RoomTypeXid,
                    [Status],
                    MarketXid,
                    RateCode,
                    Reason,
                    SourceType,
                    SourceRef,
                    ApiRequestId
                )
                VALUES
                (
                    @HotelXid,
                    @OpenClose,
                    @Date,
                    @Date,
                    @BookingAcross,
                    NULL,
                    GETDATE(),
                    @ApiUserXid,
                    @CompanyXid,
                    NULL,
                    @Date,
                    @Date,
                    @ValidOn,
                    @ValidOn,
                    @RoomTypeXid,
                    NULL,
                    @MarketXid,
                    @RateCode,
                    @Reason,
                    @SourceType,
                    @SourceRef,
                    @ApiRequestId
                );

                SELECT
                    CAST(SCOPE_IDENTITY() AS int) AS Pid,
                    CAST(1 AS bit) AS Inserted,
                    CAST(NULL AS char(1)) AS OldOpenClose,
                    CAST(NULL AS varchar(20)) AS OldSourceType,
                    CAST(NULL AS int) AS OldLastEditByXid,
                    CAST(0 AS bit) AS WasManualOverridden;
            END;
            ";

            await using var cmd = new SqlCommand(sql, conn, tx);

            AddParam(cmd, "@ApiRequestId", requestId);
            AddParam(cmd, "@HotelXid", hotelXid);
            AddParam(cmd, "@RoomTypeXid", roomTypeXid);
            AddParam(cmd, "@MarketXid", marketXid);
            AddParam(cmd, "@OpenClose", openClose);
            AddParam(cmd, "@Date", date.Date);
            AddParam(cmd, "@BookingAcross", bookingAcross);
            AddParam(cmd, "@ValidOn", validOn);
            AddParam(cmd, "@Reason", reason);
            AddParam(cmd, "@CompanyXid", companyXid);
            AddParam(cmd, "@ApiUserXid", apiUserXid);
            AddParam(cmd, "@SourceType", sourceType);
            AddParam(cmd, "@SourceRef", sourceRef);
            AddParam(cmd, "@RateCode", DBNull.Value);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("Upsert M_HotelOpenClose did not return result.");
            }

            return new UpsertOpenCloseResult
            {
                Pid = GetInt(reader, "Pid"),
                Inserted = reader.GetBoolean(reader.GetOrdinal("Inserted")),
                OldOpenClose = GetString(reader, "OldOpenClose"),
                OldSourceType = GetString(reader, "OldSourceType"),
                OldLastEditByXid = GetNullableInt(reader, "OldLastEditByXid"),
                WasManualOverridden = reader.GetBoolean(reader.GetOrdinal("WasManualOverridden"))
            };
        }

        private async Task InsertOpenCloseLogAsync(
    SqlConnection conn,
    SqlTransaction tx,
    Guid requestId,
    int hotelXid,
    int roomTypeXid,
    int marketXid,
    DateTime applyDate,
    int hotelOpenClosePid,
    string? oldOpenClose,
    string newOpenClose,
    string? oldSourceType,
    string newSourceType,
    int? oldLastEditByXid,
    int newLastEditByXid,
    bool wasManualOverridden,
    string actionStatus,
    string message,
    string? subject,
    string? docRoomName,
    string? roomName,
    string rawRequest,
    string createdBy,
    CancellationToken cancellationToken)
        {
            const string sql = @"
INSERT INTO AI_HotelOpenCloseLog
(
    RequestId,
    HotelXid,
    RoomTypeXid,
    MarketXid,
    ApplyDate,
    HotelOpenClosePid,
    OldOpenClose,
    NewOpenClose,
    OldSourceType,
    NewSourceType,
    OldLastEditByXid,
    NewLastEditByXid,
    WasManualOverridden,
    ActionStatus,
    Message,
    Subject,
    DocRoomName,
    RoomName,
    RawRequest,
    CreatedAt,
    CreatedBy
)
VALUES
(
    @RequestId,
    @HotelXid,
    @RoomTypeXid,
    @MarketXid,
    @ApplyDate,
    @HotelOpenClosePid,
    @OldOpenClose,
    @NewOpenClose,
    @OldSourceType,
    @NewSourceType,
    @OldLastEditByXid,
    @NewLastEditByXid,
    @WasManualOverridden,
    @ActionStatus,
    @Message,
    @Subject,
    @DocRoomName,
    @RoomName,
    @RawRequest,
    GETDATE(),
    @CreatedBy
);
";

            await using var cmd = new SqlCommand(sql, conn, tx);

            AddParam(cmd, "@RequestId", requestId);
            AddParam(cmd, "@HotelXid", hotelXid);
            AddParam(cmd, "@RoomTypeXid", roomTypeXid);
            AddParam(cmd, "@MarketXid", marketXid);
            AddParam(cmd, "@ApplyDate", applyDate.Date);
            AddParam(cmd, "@HotelOpenClosePid", hotelOpenClosePid);
            AddParam(cmd, "@OldOpenClose", oldOpenClose);
            AddParam(cmd, "@NewOpenClose", newOpenClose);
            AddParam(cmd, "@OldSourceType", oldSourceType);
            AddParam(cmd, "@NewSourceType", newSourceType);
            AddParam(cmd, "@OldLastEditByXid", oldLastEditByXid);
            AddParam(cmd, "@NewLastEditByXid", newLastEditByXid);
            AddParam(cmd, "@WasManualOverridden", wasManualOverridden);
            AddParam(cmd, "@ActionStatus", actionStatus);
            AddParam(cmd, "@Message", message);
            AddParam(cmd, "@Subject", subject);
            AddParam(cmd, "@DocRoomName", docRoomName);
            AddParam(cmd, "@RoomName", roomName);
            AddParam(cmd, "@RawRequest", rawRequest);
            AddParam(cmd, "@CreatedBy", createdBy);

            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        private string ResolveReason(string? itemReason, string? subject)
        {
            var defaultReason = _configuration["AiOpenClose:DefaultReason"] ?? "BOD";

            var reason = !string.IsNullOrWhiteSpace(itemReason)
                ? itemReason.Trim()
                : defaultReason;

            if (string.IsNullOrWhiteSpace(reason))
            {
                reason = !string.IsNullOrWhiteSpace(subject)
                    ? subject.Trim()
                    : "AI_OPEN_CLOSE";
            }

            return reason.Length <= 250 ? reason : reason[..250];
        }

        private static bool TryMapStatus(string? status, out string openClose)
        {
            openClose = "";

            var normalized = (status ?? "").Trim().ToUpperInvariant();

            if (normalized is "C" or "CLOSE" or "CLOSED" or "STOPSALE" or "STOP_SALE" or "BLACKOUT")
            {
                openClose = "C";
                return true;
            }

            if (normalized is "O" or "OPEN" or "REOPEN")
            {
                openClose = "O";
                return true;
            }

            return false;
        }

        private static string BuildOperationKey(
            int hotelId,
            int roomId,
            int marketXid,
            DateTime date)
        {
            return $"{hotelId}|{roomId}|{marketXid}|{date:yyyy-MM-dd}";
        }

        private static string EscapeSqlLiteral(string value)
        {
            return value.Replace("'", "''");
        }

        private static void AddParam(SqlCommand cmd, string name, object? value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }

        private static int GetInt(SqlDataReader reader, string name)
        {
            return Convert.ToInt32(reader[name]);
        }

        private static string? GetString(SqlDataReader reader, string name)
        {
            var value = reader[name];
            return value == DBNull.Value ? null : Convert.ToString(value);
        }
        private static int? GetNullableInt(SqlDataReader reader, string name)
        {
            var value = reader[name];
            return value == DBNull.Value ? null : Convert.ToInt32(value);
        }

        private sealed class UpsertOpenCloseResult
        {
            public int Pid { get; set; }

            public bool Inserted { get; set; }

            public string? OldOpenClose { get; set; }

            public string? OldSourceType { get; set; }

            public int? OldLastEditByXid { get; set; }

            public bool WasManualOverridden { get; set; }
        }

        private sealed class MarketInfo
        {
            public int MarketXid { get; set; }

            public string? MarketName { get; set; }

            public string? MarketCode { get; set; }
        }

        private sealed class OpenCloseOperation
        {
            public int Sequence { get; set; }

            public int RoomId { get; set; }

            public string? RoomName { get; set; }

            public string? DocRoomName { get; set; }

            public string OriginalStatus { get; set; } = "";

            public string OpenClose { get; set; } = "";

            public DateTime Date { get; set; }

            public MarketInfo Market { get; set; } = new();

            public string? Reason { get; set; }

            public RoomStatusResult Result { get; set; } = new();
        }

        private sealed class OperationBuildResult
        {
            public List<OpenCloseOperation> FinalOperations { get; set; } = new();

            public int OverriddenCount { get; set; }
        }
    }
}
