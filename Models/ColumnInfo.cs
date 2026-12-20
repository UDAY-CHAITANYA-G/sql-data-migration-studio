using System;
using System.Collections.Generic;
using System.Text;

namespace DatabaseMigrationTool.Models;

public sealed class ColumnInfo
{
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "";
    public bool IsNullable { get; set; }
    public bool IsIdentity { get; set; }

    public string DisplayName =>
        $"{Name} ({DataType})" +
        (IsIdentity ? " IDENTITY" : "") +
        (IsNullable ? " NULL" : " NOT NULL");
}
