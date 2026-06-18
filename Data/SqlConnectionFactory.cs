using Microsoft.Data.SqlClient;

namespace AiOpenCloseApi.Data
{
    public sealed class SqlConnectionFactory
    {
        private readonly string _connectionString;

        public SqlConnectionFactory(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("VC")
                ?? throw new InvalidOperationException("ConnectionStrings:VC is missing.");
        }

        public SqlConnection CreateConnection()
        {
            return new SqlConnection(_connectionString);
        }
    }
}
