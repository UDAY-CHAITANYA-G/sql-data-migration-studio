using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DatabaseMigrationTool.Models;

public class TablePair : INotifyPropertyChanged
{
    private string? _destinationTable;
    private bool _isAutomatic;

    public string SourceTable { get; set; } = "";

    public string? DestinationTable
    {
        get => _destinationTable;
        set
        {
            if (_destinationTable == value) return;

            _destinationTable = value;
            IsAutomatic = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PairingType));

            Mappings.Clear();
            SourceColumns.Clear();
            DestinationColumns.Clear();
        }
    }

    public bool IsAutomatic
    {
        get => _isAutomatic;
        private set
        {
            if (_isAutomatic == value) return;

            _isAutomatic = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PairingType));
        }
    }

    public string PairingType =>
        string.IsNullOrWhiteSpace(DestinationTable)
            ? "Unmatched"
            : IsAutomatic ? "Automatic" : "Manual";

    public ObservableCollection<ColumnInfo> SourceColumns { get; } = new();

    public ObservableCollection<ColumnInfo> DestinationColumns { get; } = new();

    public ObservableCollection<ColumnMapping> Mappings { get; } = new();

    public void SetAutomaticDestination(string? destinationTable)
    {
        _destinationTable = destinationTable;
        IsAutomatic = true;
        OnPropertyChanged(nameof(DestinationTable));
        OnPropertyChanged(nameof(PairingType));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}