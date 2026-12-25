namespace DayZUM.V5.Models;

public sealed class NavigationItem : ObservableObject
{
    private bool _isSelected;

    public NavigationItem(string key, string title, string glyph, string group, string state, bool isSelected = false)
    {
        Key = key;
        Title = title;
        Glyph = glyph;
        Group = group;
        State = state;
        _isSelected = isSelected;
    }

    public string Key { get; }
    public string Title { get; }
    public string Glyph { get; }
    public string Group { get; }
    public string State { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
