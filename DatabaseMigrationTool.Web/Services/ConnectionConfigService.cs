using Microsoft.Data.SqlClient;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DatabaseMigrationTool.Web.Services;

public sealed class ConnectionProfile
{
    public string Server { get; set; } = "";
    public bool IntegratedSecurity { get; set; } = true;
    public string UserId { get; set; } = "";
    public string Password { get; set; } = "";
    public bool TrustServerCertificate { get; set; } = true;

    public string ToConnectionString(string? database = null)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Server,
            IntegratedSecurity = IntegratedSecurity,
            TrustServerCertificate = TrustServerCertificate,
            ConnectTimeout = 15,
            ApplicationName = "DatabaseMigrationTool.Web"
        };

        if (!IntegratedSecurity)
        {
            builder.UserID = UserId;
            builder.Password = Password;
        }

        if (!string.IsNullOrWhiteSpace(database))
        {
            builder.InitialCatalog = database;
        }

        return builder.ConnectionString;
    }

    public static ConnectionProfile FromConnectionString(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        return new ConnectionProfile
        {
            Server = builder.DataSource,
            IntegratedSecurity = builder.IntegratedSecurity,
            UserId = builder.UserID,
            Password = builder.Password,
            TrustServerCertificate = builder.TrustServerCertificate
        };
    }
}

public sealed class ConnectionConfigService
{
    private readonly string _appSettingsPath;
    private readonly object _lock = new();

    public ConnectionProfile Source { get; private set; }
    public ConnectionProfile Destination { get; private set; }

    public ConnectionConfigService(IWebHostEnvironment env)
    {
        _appSettingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(_appSettingsPath))
        {
            _appSettingsPath = Path.Combine(env.ContentRootPath, "..", "appsettings.json");
        }

        var config = new ConfigurationBuilder()
            .AddJsonFile(_appSettingsPath, optional: true, reloadOnChange: false)
            .Build();

        var srcConn = config.GetConnectionString("SourceConnection")
            ?? "Server=localhost;Integrated Security=True;TrustServerCertificate=True;";
        var dstConn = config.GetConnectionString("DestinationConnection")
            ?? "Server=localhost;Integrated Security=True;TrustServerCertificate=True;";

        Source = ConnectionProfile.FromConnectionString(srcConn);
        Destination = ConnectionProfile.FromConnectionString(dstConn);
    }

    public void UpdateProfiles(ConnectionProfile source, ConnectionProfile destination, bool persistToDisk = false)
    {
        lock (_lock)
        {
            Source = source;
            Destination = destination;

            if (persistToDisk && File.Exists(_appSettingsPath))
            {
                var json = File.ReadAllText(_appSettingsPath);
                var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })?.AsObject()
                           ?? new JsonObject();

                var connStrings = root["ConnectionStrings"]?.AsObject() ?? new JsonObject();
                connStrings["SourceConnection"] = Source.ToConnectionString();
                connStrings["DestinationConnection"] = Destination.ToConnectionString();
                root["ConnectionStrings"] = connStrings;

                File.WriteAllText(_appSettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }

    public string GetRawConnectionStringsJson()
    {
        var obj = new
        {
            ConnectionStrings = new
            {
                SourceConnection = Source.ToConnectionString(),
                DestinationConnection = Destination.ToConnectionString()
            }
        };
        return JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true });
    }

    public void UpdateFromRawJson(string rawJson, bool persistToDisk = false)
    {
        var root = JsonNode.Parse(rawJson, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })?.AsObject()
                   ?? throw new InvalidOperationException("Invalid JSON object.");

        var connNode = root["ConnectionStrings"]?.AsObject() ?? root;
        var srcConn = connNode["SourceConnection"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Missing 'SourceConnection' in JSON.");
        var dstConn = connNode["DestinationConnection"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Missing 'DestinationConnection' in JSON.");

        var src = ConnectionProfile.FromConnectionString(srcConn);
        var dst = ConnectionProfile.FromConnectionString(dstConn);
        UpdateProfiles(src, dst, persistToDisk);
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        try
        {
            await using var conn = new SqlConnection(profile.ToConnectionString("master"));
            await conn.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT @@SERVERNAME, @@VERSION;", conn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            string serverName = profile.Server;
            if (await reader.ReadAsync(ct))
            {
                serverName = reader.IsDBNull(0) ? profile.Server : reader.GetString(0);
            }
            return (true, $"Connected to {serverName}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
