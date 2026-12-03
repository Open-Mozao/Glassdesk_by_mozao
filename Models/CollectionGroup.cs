using System.Collections.ObjectModel;

namespace GlassDesk.Models;

/// <summary>
/// 标签页容器：一组分组，主界面通过标签页切换。
/// </summary>
public sealed class CollectionGroup : ObservableObject
{
    private string _name;
    private Collection? _selectedCollection;

    public CollectionGroup(string name, string? id = null)
    {
        _name = name;
        Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
    }

    public string Id { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public ObservableCollection<Collection> Collections { get; } = new();

    public Collection? SelectedCollection
    {
        get => _selectedCollection;
        set => SetProperty(ref _selectedCollection, value);
    }
}
