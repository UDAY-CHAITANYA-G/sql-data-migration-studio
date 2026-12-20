
using Microsoft.Extensions.Configuration;
using Microsoft.Data.SqlClient;

namespace DatabaseMigrationTool.Configuration;

public class AppConfiguration
{
    private readonly IConfiguration _configuration;

    public AppConfiguration()
    {
        _configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
            .Build();
    }

    public string SourceConnectionString =>
        _configuration.GetConnectionString("SourceConnection")
        ?? throw new InvalidOperationException("Source connection string is missing.");

    public string DestinationConnectionString =>
        _configuration.GetConnectionString("DestinationConnection")
        ?? throw new InvalidOperationException("Destination connection string is missing.");

    public string SourceServer =>
        new SqlConnectionStringBuilder(SourceConnectionString).DataSource;

    public string DestinationServer =>
        new SqlConnectionStringBuilder(DestinationConnectionString).DataSource;

    public string SourceAuthentication =>
        new SqlConnectionStringBuilder(SourceConnectionString).IntegratedSecurity
            ? "Windows Authentication"
            : "SQL Server Authentication";

    public string DestinationAuthentication =>
        new SqlConnectionStringBuilder(DestinationConnectionString).IntegratedSecurity
            ? "Windows Authentication"
            : "SQL Server Authentication";
}
