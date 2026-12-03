using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace GlassDesk.Models;

/// <summary>
/// 分组 / 围栏：一个分组内的应用集合，以及这个分组独立的 Dock 设置。
/// 分组切换时，Dock 预览和设置面板都使用当前 Collection 的 Settings 实例。
/// </summary>
public sealed class Collection : ObservableObject
{
    private readonly DockSettings _settings;
    private readonly List<AppItem> _savedItems = new();

    private DockSettings _savedSettings;
    private string _name;
    private bool _isDirty;
    private bool _suppressDirty;

    public Collection(string name, string? id = null, DockSettings? settings = null)
    {
        _name = name;
        Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
        _settings = settings ?? new DockSettings();
        _savedSettings = _settings.Snapshot();

        _settings.PropertyChanged += OnSettingsPropertyChanged;
        _settings.PlacementChanged += MarkDirty;
        Items.CollectionChanged += OnItemsChanged;

        CaptureSnapshot();
    }

    public string Id { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public DockSettings Settings => _settings;

    public ObservableCollection<AppItem> Items { get; } = new();

    public int Count => Items.Count;

    /// <summary>当前分组是否有尚未保存到 settings.json 的修改。</summary>
    public bool IsDirty => _isDirty;

    public event EventHandler? DirtyChanged;

    /// <summary>设置面板/加载流程直接改了值，标记为有未保存修改。</summary>
    public void MarkDirty()
    {
        if (_suppressDirty || _isDirty) return;

        _isDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>保存成功后调用：记录当前状态为“上次保存值”。</summary>
    public void MarkClean()
    {
        CaptureSnapshot();

        if (!_isDirty) return;

        _isDirty = false;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>丢弃未保存修改：恢复上次保存的设置与 AppItem 列表。</summary>
    public void RestoreSnapshot()
    {
        _suppressDirty = true;
        try
        {
            _settings.CopyFrom(_savedSettings);

            Items.Clear();
            foreach (var saved in _savedItems)
                Items.Add(saved.CloneForSnapshot());
        }
        finally
        {
            _suppressDirty = false;
        }

        _isDirty = false;
        CaptureSnapshot();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(IsDirty));
    }

    private void CaptureSnapshot()
    {
        _savedSettings = _settings.Snapshot();
        _savedItems.Clear();
        foreach (var item in Items)
            _savedItems.Add(item.CloneForSnapshot());
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e) => MarkDirty();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        MarkDirty();
        OnPropertyChanged(nameof(Count));
    }
}
