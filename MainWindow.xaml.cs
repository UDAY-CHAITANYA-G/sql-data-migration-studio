using System.Collections.ObjectModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using DatabaseMigrationTool.Models;
using DatabaseMigrationTool.Services;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
namespace DatabaseMigrationTool;
using DatabaseMigrationTool.Configuration;

public partial class MainWindow : Window
{
    private readonly SqlMigrationService _service = new();
    public ObservableCollection<ColumnMapping> Mappings { get; } = new();
    private bool _loading;
    private sealed class SavedTablePair
    {
        public string SourceTable { get; set; } = "";
        public string? DestinationTable { get; set; }

        public List<SavedColumnMapping> Mappings { get; set; } = new();
    }

    private sealed class SavedColumnMapping
    {
        public string SourceColumn { get; set; } = "";
        public string DestinationColumn { get; set; } = "";
        public bool Include { get; set; } = true;
    }
    private List<string> SelectedSourceTables =>
    SourceTableCombo.SelectedItems.Cast<string>().ToList();

    private List<string> SelectedDestinationTables =>
        DestinationTableCombo.SelectedItems.Cast<string>().ToList();
    public ObservableCollection<TablePair> TablePairs { get; } = new();

    public ObservableCollection<string> DestinationTableOptions { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        var configuration = new AppConfiguration();

        SourceServerText.Text = configuration.SourceServer;
        SourceAuthenticationText.Text = configuration.SourceAuthentication;

        DestinationServerText.Text = configuration.DestinationServer;
        DestinationAuthenticationText.Text = configuration.DestinationAuthentication;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _loading = true;

            var sourceDatabases = await _service.GetSourceDatabasesAsync();
            var destinationDatabases = await _service.GetDestinationDatabasesAsync();

            SourceDatabaseCombo.ItemsSource = sourceDatabases;
            DestinationDatabaseCombo.ItemsSource = destinationDatabases;

            if (sourceDatabases.Count > 0)
                SourceDatabaseCombo.SelectedIndex = 0;

            if (destinationDatabases.Count > 0)
                DestinationDatabaseCombo.SelectedIndex =
                    destinationDatabases.Count > 1 ? 1 : 0;

            if (SourceDatabaseCombo.SelectedItem is string initialSource)
            {
                SourceTableCombo.ItemsSource =
                    await _service.GetSourceTablesAsync(initialSource);
            }

            if (DestinationDatabaseCombo.SelectedItem is string initialDestination)
            {
                var destinationTables =
                    await _service.GetDestinationTablesAsync(initialDestination);

                SetDestinationTables(destinationTables);
            }

            BuildTablePairs();

            StatusText.Text =
                $"Connected. Source: {sourceDatabases.Count} databases; " +
                $"Destination: {destinationDatabases.Count} databases.";

            TransferButton.IsEnabled =
                sourceDatabases.Count > 0 && destinationDatabases.Count > 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Connection failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            StatusText.Text = "Connection failed.";
        }
        finally
        {
            _loading = false;
        }
    }
    private async void Database_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        if (ReferenceEquals(sender, SourceDatabaseCombo) && SourceDatabaseCombo.SelectedItem is string sourceDb)
        {
            try { SourceTableCombo.ItemsSource = await _service.GetSourceTablesAsync(sourceDb); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Could not load source tables"); }
        }
        else if (ReferenceEquals(sender, DestinationDatabaseCombo) &&
                 DestinationDatabaseCombo.SelectedItem is string destinationDb)
        {
            //try { DestinationTableCombo.ItemsSource = await _service.GetTablesAsync(ServerTextBox.Text.Trim(), destinationDb); }
            //catch (Exception ex) { MessageBox.Show(ex.Message, "Could not load destination tables"); }
            try
            {
                var destinationTables = await _service.GetDestinationTablesAsync(destinationDb);

                SetDestinationTables(destinationTables);
                BuildTablePairs();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Could not load destination tables");
            }
        }
    }
    private async void LoadMappings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sourceTables = SelectedSourceTables;
            var destinationTables = SelectedDestinationTables;

            if (sourceTables.Count == 0 || destinationTables.Count == 0)
            {
                MessageBox.Show("Select source and destination tables first.");
                return;
            }

            if (sourceTables.Count != destinationTables.Count)
            {
                MessageBox.Show(
                    "Please select the same number of source and destination tables.");
                return;
            }

            //string server = ServerTextBox.Text.Trim();
            string sourceDb = SourceDatabaseCombo.SelectedItem?.ToString() ?? "";
            string destinationDb = DestinationDatabaseCombo.SelectedItem?.ToString() ?? "";

            if (string.IsNullOrWhiteSpace(sourceDb) ||
                string.IsNullOrWhiteSpace(destinationDb))
            {
                MessageBox.Show("Select both databases.");
                return;
            }

            BuildTablePairs();

            // Folder containing individual table mapping JSON files
            string mappingFolder = Path.Combine(
                AppContext.BaseDirectory,
                "ColumnMapingsjson");

            int loadedCount = 0;
            int restoredCount = 0;

            foreach (var pair in TablePairs)
            {
                if (string.IsNullOrWhiteSpace(pair.DestinationTable))
                    continue;

                pair.Mappings.Clear();
                pair.SourceColumns.Clear();
                pair.DestinationColumns.Clear();

                var sourceColumns = await _service.GetSourceColumnsAsync(sourceDb, pair.SourceTable);

                var destinationColumns = await _service.GetDestinationColumnsAsync(destinationDb, pair.DestinationTable);

                foreach (var column in sourceColumns)
                    pair.SourceColumns.Add(column);

                foreach (var column in destinationColumns)
                    pair.DestinationColumns.Add(column);

                // Create automatic mappings first
                foreach (var sourceColumn in sourceColumns)
                {
                    var match = destinationColumns.FirstOrDefault(c =>
                        string.Equals(
                            c.Name,
                            sourceColumn.Name,
                            StringComparison.OrdinalIgnoreCase));

                    pair.Mappings.Add(new ColumnMapping
                    {
                        SourceColumn = sourceColumn.Name,
                        DestinationColumn = match?.Name ?? "",
                        Include = match != null
                    });
                }

                // Load the individual JSON file for this destination table
                string fileName =
                    pair.DestinationTable.Replace(".", "_") + ".json";

                string filePath = Path.Combine(mappingFolder, fileName);

                if (File.Exists(filePath))
                {
                    string savedJson = File.ReadAllText(filePath);

                    var savedPair = JsonSerializer.Deserialize<SavedTablePair>(
                        savedJson,
                        new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });

                    if (savedPair != null &&
                        string.Equals(
                            savedPair.SourceTable,
                            pair.SourceTable,
                            StringComparison.OrdinalIgnoreCase) &&
                        savedPair.Mappings != null)
                    {
                        pair.Mappings.Clear();

                        foreach (var savedMapping in savedPair.Mappings)
                        {
                            bool sourceExists = sourceColumns.Any(c =>
                                string.Equals(
                                    c.Name,
                                    savedMapping.SourceColumn,
                                    StringComparison.OrdinalIgnoreCase));

                            if (!sourceExists)
                                continue;

                            bool destinationExists =
                                string.IsNullOrWhiteSpace(savedMapping.DestinationColumn) ||
                                destinationColumns.Any(c =>
                                    string.Equals(
                                        c.Name,
                                        savedMapping.DestinationColumn,
                                        StringComparison.OrdinalIgnoreCase));

                            pair.Mappings.Add(new ColumnMapping
                            {
                                SourceColumn = savedMapping.SourceColumn,
                                DestinationColumn = destinationExists
                                    ? savedMapping.DestinationColumn
                                    : "",
                                Include = savedMapping.Include && destinationExists
                            });
                        }

                        // Add automatic mappings for newly added source columns
                        foreach (var sourceColumn in sourceColumns)
                        {
                            bool alreadyMapped = pair.Mappings.Any(m =>
                                string.Equals(
                                    m.SourceColumn,
                                    sourceColumn.Name,
                                    StringComparison.OrdinalIgnoreCase));

                            if (!alreadyMapped)
                            {
                                var match = destinationColumns.FirstOrDefault(c =>
                                    string.Equals(
                                        c.Name,
                                        sourceColumn.Name,
                                        StringComparison.OrdinalIgnoreCase));

                                pair.Mappings.Add(new ColumnMapping
                                {
                                    SourceColumn = sourceColumn.Name,
                                    DestinationColumn = match?.Name ?? "",
                                    Include = match != null
                                });
                            }
                        }

                        restoredCount++;
                    }
                }

                loadedCount++;
            }

            StatusText.Text =
                $"Loaded {loadedCount} table pairs. " +
                $"Restored saved mappings for {restoredCount} pairs.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.ToString(),
                "Mapping error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }


    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (TablePairs.Count == 0)
            {
                MessageBox.Show("Load column mappings first.");
                return;
            }

            var previewLines = new List<string>();

            foreach (var pair in TablePairs)
            {
                var included = pair.Mappings
                    .Where(m => m.Include)
                    .ToList();

                if (included.Count == 0)
                {
                    MessageBox.Show(
                        $"No columns selected for table: {pair.SourceTable}");
                    return;
                }

                var missing = included
                    .Where(m => string.IsNullOrWhiteSpace(m.DestinationColumn))
                    .ToList();

                if (missing.Count > 0)
                {
                    MessageBox.Show(
                        $"Please select destination columns for all included mappings in table: {pair.SourceTable}");
                    return;
                }

                previewLines.Add(
                    $"SOURCE TABLE: {pair.SourceTable}");

                previewLines.Add(
                    $"DESTINATION TABLE: {pair.DestinationTable}");

                previewLines.Add("----------------------------------------");

                foreach (var mapping in included)
                {
                    previewLines.Add(
                        $"{mapping.SourceColumn}  →  {mapping.DestinationColumn}");
                }

                previewLines.Add("");
            }

            MessageBox.Show(
                string.Join(Environment.NewLine, previewLines),
                "Column Mapping Preview",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Preview Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }


    private async void Transfer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (TablePairs.Count == 0)
            {
                MessageBox.Show("Load column mappings first.");
                return;
            }

            //string server = ServerTextBox.Text.Trim();
            string sourceDb = SourceDatabaseCombo.SelectedItem?.ToString() ?? "";
            string destinationDb = DestinationDatabaseCombo.SelectedItem?.ToString() ?? "";

            if (string.IsNullOrWhiteSpace(sourceDb) ||
                string.IsNullOrWhiteSpace(destinationDb))
            {
                MessageBox.Show("Select the server and both databases.");
                return;
            }

            var modeText =
                (ModeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString()
                ?? "Append";

            var mode = modeText switch
            {
                "Skip Duplicates" => "SkipDuplicates",
                "Upsert" => "Upsert",
                "Truncate and Reload" => "TruncateAndReload",
                _ => "Append"
            };

            //if ((mode == "SkipDuplicates" || mode == "Upsert") &&
            //    keys.Count == 0)
            //{
            //    MessageBox.Show(
            //        "Enter destination key column name(s) for this migration mode.");
            //    return;
            //}

            // Validate all table mappings before starting
            foreach (var pair in TablePairs)
            {
                var included = pair.Mappings
                    .Where(m => m.Include)
                    .ToList();

                if (included.Count == 0)
                {
                    MessageBox.Show(
                        $"No columns selected for {pair.SourceTable}.");
                    return;
                }

                if (included.Any(m =>
                    string.IsNullOrWhiteSpace(m.DestinationColumn)))
                {
                    MessageBox.Show(
                        $"Some destination columns are missing for {pair.SourceTable}.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(pair.DestinationTable))
                {
                    MessageBox.Show(
                        $"Destination table is missing for {pair.SourceTable}.");
                    return;
                }
            }

            string tableList = string.Join(
                Environment.NewLine,
                TablePairs.Select(p =>
                    $"{p.SourceTable}  →  {p.DestinationTable}"));

            var confirmation = MessageBox.Show(
                $"Transfer the following {TablePairs.Count} table pairs?\n\n" +
                $"{tableList}\n\n" +
                $"Source Database: {sourceDb}\n" +
                $"Destination Database: {destinationDb}\n" +
                $"Mode: {modeText}\n\n" +
                "Ensure you have a destination backup.",
                "Confirm Migration",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirmation != MessageBoxResult.Yes)
                return;

            TransferButton.IsEnabled = false;

            var summaryLines = new List<string>();

            long totalRead = 0;
            long totalInserted = 0;
            long totalUpdated = 0;
            long totalSkipped = 0;

            int successCount = 0;
            int failedCount = 0;

            for (int i = 0; i < TablePairs.Count; i++)
            {
                var pair = TablePairs[i];

                try
                {
                    StatusText.Text =
                        $"Transferring table {i + 1} of {TablePairs.Count}: " +
                        $"{pair.SourceTable}...";

                    var includedMappings = pair.Mappings
                        .Where(m => m.Include)
                        .Select(m => new ColumnMapping
                        {
                            SourceColumn = m.SourceColumn,
                            DestinationColumn = m.DestinationColumn,
                            Include = true
                        })
                        .ToList();
                    var pairKeys = new List<string>();

                    if (mode == "SkipDuplicates" || mode == "Upsert")
                    {
                        pairKeys = await _service.GetPrimaryKeyColumnsAsync(
                            destinationDb,
                            pair.DestinationTable!);

                        if (pairKeys.Count == 0)
                        {
                            throw new Exception(
                                $"No primary key found for {pair.DestinationTable}. " +
                                "Skip Duplicates and Upsert require a destination primary key.");
                        }
                    }
                    var result = await _service.TransferAsync(
                        sourceDb,
                        pair.SourceTable,
                        destinationDb,
                        pair.DestinationTable!,
                        includedMappings,
                        mode,
                        pairKeys);

                    totalRead += result.Read;
                    totalInserted += result.Inserted;
                    totalUpdated += result.Updated;
                    totalSkipped += result.Skipped;

                    successCount++;

                    summaryLines.Add(
                        $"SUCCESS: {pair.SourceTable} → {pair.DestinationTable}\n" +
                        $"Read: {result.Read:N0}, " +
                        $"Inserted: {result.Inserted:N0}, " +
                        $"Updated: {result.Updated:N0}, " +
                        $"Skipped: {result.Skipped:N0}");
                }
                catch (Exception ex)
                {
                    failedCount++;

                    summaryLines.Add(
                        $"FAILED: {pair.SourceTable} → {pair.DestinationTable}\n" +
                        $"Error: {ex.Message}");
                }
            }

            StatusText.Text =
                $"Migration finished. Successful: {successCount}, Failed: {failedCount}.";

            string finalSummary =
                $"Migration Summary\n\n" +
                $"Successful tables: {successCount}\n" +
                $"Failed tables: {failedCount}\n\n" +
                $"Total Read: {totalRead:N0}\n" +
                $"Total Inserted: {totalInserted:N0}\n" +
                $"Total Updated: {totalUpdated:N0}\n" +
                $"Total Skipped: {totalSkipped:N0}\n\n" +
                string.Join("\n\n", summaryLines);

            MessageBox.Show(
                finalSummary,
                "Migration Results",
                MessageBoxButton.OK,
                failedCount > 0
                    ? MessageBoxImage.Warning
                    : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Migration failed: " + ex.Message;

            MessageBox.Show(
                ex.ToString(),
                "Migration Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            TransferButton.IsEnabled = true;
        }
    }

    private bool SelectionsValid()
    {
        if (SourceDatabaseCombo.SelectedItem is not string ||
            DestinationDatabaseCombo.SelectedItem is not string ||
            SourceTableCombo.SelectedItem is not string ||
            DestinationTableCombo.SelectedItem is not string)
        {
            MessageBox.Show("Select source and destination databases and tables first.");
            return false;
        }
        return true;
    }

    private void Table_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        //int sourceCount = SourceTableCombo.SelectedItems.Count;
        //int destinationCount = DestinationTableCombo.SelectedItems.Count;

        //StatusText.Text =
        //    $"Selected source tables: {sourceCount} | " +
        //    $"Selected destination tables: {destinationCount}";
        BuildTablePairs();
    }



    private void BuildTablePairs()
    {
        TablePairs.Clear();

        var sourceTables = SelectedSourceTables;
        var destinationTables = SelectedDestinationTables;

        if (sourceTables.Count == 0 || destinationTables.Count == 0)
        {
            StatusText.Text =
                "Select source and destination tables.";

            return;
        }

        if (sourceTables.Count != destinationTables.Count)
        {
            StatusText.Text =
                $"Select the same number of tables. " +
                $"Source: {sourceTables.Count}, " +
                $"Destination: {destinationTables.Count}";

            return;
        }

        for (int i = 0; i < sourceTables.Count; i++)
        {
            var pair = new TablePair
            {
                SourceTable = sourceTables[i],
                DestinationTable = destinationTables[i]
            };

            TablePairs.Add(pair);
        }

        StatusText.Text =
            $"Ready to map {TablePairs.Count} table pairs.";
    }

    private void SetDestinationTables(List<string> tables)
    {
        DestinationTableCombo.ItemsSource = tables;

        DestinationTableOptions.Clear();

        foreach (var table in tables)
        {
            DestinationTableOptions.Add(table);
        }
    }


    private void SaveMappings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (TablePairs.Count == 0)
            {
                MessageBox.Show("Load column mappings first.");
                return;
            }

            string mappingFolder = Path.Combine(
                AppContext.BaseDirectory,
                "ColumnMapingsjson");

            Directory.CreateDirectory(mappingFolder);

            foreach (var pair in TablePairs)
            {
                if (string.IsNullOrWhiteSpace(pair.DestinationTable))
                    continue;

                var config = new
                {
                    SourceTable = pair.SourceTable,
                    DestinationTable = pair.DestinationTable,

                    Mappings = pair.Mappings.Select(mapping => new
                    {
                        SourceColumn = mapping.SourceColumn,
                        DestinationColumn = mapping.DestinationColumn,
                        Include = mapping.Include
                    }).ToList()
                };

                // Convert schema.table into a safe file name.
                string fileName = pair.DestinationTable.Replace(".", "_") + ".json";

                string filePath = Path.Combine(mappingFolder, fileName);

                string json = JsonSerializer.Serialize(
                    config,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });

                File.WriteAllText(filePath, json);
            }

            MessageBox.Show(
                $"Mappings saved successfully!\n\nFolder: {mappingFolder}",
                "Save Mappings",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Save Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

}
