using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations;

namespace AiOpenCloseApi.Models
{
    public sealed class UpdateInventoryStatusRequest
    {
        [Range(1, int.MaxValue)]
        public int HotelId { get; set; }

        [MaxLength(500)]
        public string? Subject { get; set; }

        [Required]
        [MinLength(1)]
        public List<RoomStatusMap> RoomStatus { get; set; } = new();
    }

    public sealed class RoomStatusMap
    {
        [Required]
        [MinLength(1)]
        public List<HotelMap> HotelMap { get; set; } = new();

        public List<HotelMap> SuggestHotelMap { get; set; } = new();

        [MaxLength(500)]
        public string? DocRoomName { get; set; }

        [Required]
        [MaxLength(20)]
        public string Status { get; set; } = "";

        [Required]
        [MinLength(1)]
        public List<string> ApplyDate { get; set; } = new();
    }

    public sealed class HotelMap
    {
        [Range(1, int.MaxValue)]
        public int? RoomId { get; set; }

        [MaxLength(300)]
        public string? RoomName { get; set; }
    }

    public sealed class UpdateInventoryStatusResponse
    {
        public Guid RequestId { get; set; }

        public int HotelId { get; set; }

        [MaxLength(500)]
        public string? Subject { get; set; }

        public UpdateInventorySummary Summary { get; set; } = new();

        public List<RoomStatusResult> RoomStatus { get; set; } = new();

        public List<string> Warnings { get; set; } = new();
    }

    public sealed class UpdateInventorySummary
    {
        public int Inserted { get; set; }

        public int Updated { get; set; }

        public int Skipped { get; set; }

        public int Overridden { get; set; }

        public int ManualOverridden { get; set; }

        public int ProcessedOperations { get; set; }
    }

    public sealed class RoomStatusResult
    {
        [Range(1, int.MaxValue)]
        public int? RoomId { get; set; }

        [MaxLength(300)]
        public string? RoomName { get; set; }

        [MaxLength(500)]
        public string? DocRoomName { get; set; }

        public string Status { get; set; } = "";

        public string OpenClose { get; set; } = "";

        public List<string> ApplyDate { get; set; } = new();

        public string UpdateStatus { get; set; } = "";

        public List<OpenCloseDateResult> DateResults { get; set; } = new();

        public List<string> Warnings { get; set; } = new();
    }

    public sealed class OpenCloseDateResult
    {
        public string Date { get; set; } = "";

        public int MarketXid { get; set; }

        public string? MarketCode { get; set; }

        public string? MarketName { get; set; }

        public string OpenClose { get; set; } = "";

        public string Status { get; set; } = "";

        public int? HotelOpenClosePid { get; set; }

        public bool WasManualOverridden { get; set; }

        public string? Warning { get; set; }

        public string Message { get; set; } = "";
    }
}
