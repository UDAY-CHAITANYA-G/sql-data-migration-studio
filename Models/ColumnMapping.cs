namespace DatabaseMigrationTool.Models;

public sealed class ColumnMapping
{
    public string SourceColumn { get; set; } = "";
    public string DestinationColumn { get; set; } = "";
    public bool Include { get; set; } = true;
}
