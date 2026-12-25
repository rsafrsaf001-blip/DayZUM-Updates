using System.Xml.Linq;

namespace DayZUM.V5.Models;

public sealed class EconomyTypeEntry : ObservableObject
{
    private int _nominal;
    private int _minimum;
    private int _lifetime;
    private int _restock;
    private int _quantityMinimum;
    private int _quantityMaximum;

    internal EconomyTypeEntry(string name, string filePath, string sourceLabel, XElement element,
        int nominal, int minimum, int lifetime, int restock, int quantityMinimum, int quantityMaximum,
        string category, string usage)
    {
        Name = name; FilePath = filePath; SourceLabel = sourceLabel; Element = element;
        OriginalNominal = _nominal = nominal; OriginalMinimum = _minimum = minimum; OriginalLifetime = _lifetime = lifetime;
        OriginalRestock = _restock = restock; OriginalQuantityMinimum = _quantityMinimum = quantityMinimum;
        OriginalQuantityMaximum = _quantityMaximum = quantityMaximum; Category = category; Usage = usage;
    }

    public string Name { get; }
    public string FilePath { get; }
    public string SourceLabel { get; }
    public string Category { get; }
    public string Usage { get; }
    public int OriginalNominal { get; }
    public int OriginalMinimum { get; }
    public int OriginalLifetime { get; }
    public int OriginalRestock { get; }
    public int OriginalQuantityMinimum { get; }
    public int OriginalQuantityMaximum { get; }
    public int Nominal { get => _nominal; set { if (SetProperty(ref _nominal, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Minimum { get => _minimum; set { if (SetProperty(ref _minimum, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Lifetime { get => _lifetime; set { if (SetProperty(ref _lifetime, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Restock { get => _restock; set { if (SetProperty(ref _restock, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int QuantityMinimum { get => _quantityMinimum; set { if (SetProperty(ref _quantityMinimum, Math.Clamp(value, -1, 100))) OnPropertyChanged(nameof(IsModified)); } }
    public int QuantityMaximum { get => _quantityMaximum; set { if (SetProperty(ref _quantityMaximum, Math.Clamp(value, -1, 100))) OnPropertyChanged(nameof(IsModified)); } }
    public XElement Element { get; }
    public bool IsModified => Nominal != OriginalNominal || Minimum != OriginalMinimum || Lifetime != OriginalLifetime ||
                              Restock != OriginalRestock || QuantityMinimum != OriginalQuantityMinimum || QuantityMaximum != OriginalQuantityMaximum;
}

public sealed class EconomyEventEntry : ObservableObject
{
    private int _nominal;
    private int _minimum;
    private int _maximum;
    private int _lifetime;
    private int _restock;
    private bool _active;

    internal EconomyEventEntry(string name, string filePath, string sourceLabel, XElement element, int nominal, int minimum,
        int maximum, int lifetime, int restock, bool active)
    {
        Name = name; FilePath = filePath; SourceLabel = sourceLabel; Element = element;
        OriginalNominal = _nominal = nominal; OriginalMinimum = _minimum = minimum; OriginalMaximum = _maximum = maximum;
        OriginalLifetime = _lifetime = lifetime; OriginalRestock = _restock = restock; OriginalActive = _active = active;
    }

    public string Name { get; }
    public string FilePath { get; }
    public string SourceLabel { get; }
    public int OriginalNominal { get; }
    public int OriginalMinimum { get; }
    public int OriginalMaximum { get; }
    public int OriginalLifetime { get; }
    public int OriginalRestock { get; }
    public bool OriginalActive { get; }
    public int Nominal { get => _nominal; set { if (SetProperty(ref _nominal, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Minimum { get => _minimum; set { if (SetProperty(ref _minimum, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Maximum { get => _maximum; set { if (SetProperty(ref _maximum, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Lifetime { get => _lifetime; set { if (SetProperty(ref _lifetime, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public int Restock { get => _restock; set { if (SetProperty(ref _restock, Math.Max(0, value))) OnPropertyChanged(nameof(IsModified)); } }
    public bool Active { get => _active; set { if (SetProperty(ref _active, value)) OnPropertyChanged(nameof(IsModified)); } }
    public XElement Element { get; }
    public bool IsModified => Nominal != OriginalNominal || Minimum != OriginalMinimum || Maximum != OriginalMaximum ||
                              Lifetime != OriginalLifetime || Restock != OriginalRestock || Active != OriginalActive;
}

public sealed class EconomyGlobalEntry : ObservableObject
{
    private decimal _value;
    internal EconomyGlobalEntry(string name, string type, string filePath, string sourceLabel, XElement element, decimal value)
    {
        Name = name; Type = type; FilePath = filePath; SourceLabel = sourceLabel; Element = element; OriginalValue = _value = value;
    }
    public string Name { get; }
    public string Type { get; }
    public string FilePath { get; }
    public string SourceLabel { get; }
    public decimal OriginalValue { get; }
    public decimal Value { get => _value; set { if (SetProperty(ref _value, Math.Clamp(value, 0, 1_000_000))) OnPropertyChanged(nameof(IsModified)); } }
    public XElement Element { get; }
    public bool IsModified => Value != OriginalValue;
}

public sealed record EconomyScanResult(
    string DatabaseDirectory,
    IReadOnlyList<EconomyTypeEntry> Types,
    IReadOnlyList<EconomyEventEntry> Events,
    IReadOnlyList<EconomyGlobalEntry> Globals,
    IReadOnlyList<string> Warnings,
    int XmlFilesScanned);
