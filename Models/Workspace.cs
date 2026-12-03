using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace GlassDesk.Models;

/// <summary>
/// 整个工作区：标签页集合 + 当前选中的标签页/分组。
/// 每个 Collection 持有自己的 DockSettings；Workspace.Dock 只是当前活动分组的别名。
/// </summary>
public sealed class Workspace : ObservableObject
{
    private readonly DockSettings _fallbackSettings = new();
    private GlobalSettings _globalSavedSettings = new();
    private CollectionGroup? _selectedGroup;
    private bool _globalDirty;

    public Workspace()
    {
        _globalSavedSettings = Global.Snapshot();
        Groups.CollectionChanged += OnGroupsChanged;
        Global.PropertyChanged += OnGlobalPropertyChanged;
    }

    /// <summary>跨分组共享的设置（开机启动、性能、主题、设置窗口位置）。</summary>
    public GlobalSettings Global { get; } = new();

    /// <summary>当前活动分组的设置别名；XAML 里的 Dock.* 绑定继续有效。</summary>
    public DockSettings Dock => ActiveCollection?.Settings ?? _fallbackSettings;

    public Collection? ActiveCollection => SelectedCollection;

    public string ActiveCollectionId => ActiveCollection?.Id ?? "";

    public ObservableCollection<CollectionGroup> Groups { get; } = new();

    public int GroupCount => Groups.Count;

    public bool GlobalDirty => _globalDirty;

    public bool HasUnsavedChanges => _globalDirty || Groups.Any(g => g.Collections.Any(c => c.IsDirty));

    public CollectionGroup? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (!SetProperty(ref _selectedGroup, value))
                return;

            // 新选中的标签页还没选分组时，自动选第一个
            if (value is { SelectedCollection: null } && value.Collections.Count > 0)
                value.SelectedCollection = value.Collections[0];

            RaiseActiveCollectionChanged();
        }
    }

    public Collection? SelectedCollection => SelectedGroup?.SelectedCollection;

    public CollectionGroup AddGroup(string name)
    {
        var group = new CollectionGroup(name);
        var collection = new Collection("默认分组");
        collection.MarkClean();

        group.Collections.Add(collection);
        group.SelectedCollection = collection;

        Groups.Add(group);
        SelectedGroup = group;
        return group;
    }

    public Collection AddCollection(string name)
    {
        var group = SelectedGroup ?? AddGroup("标签页 1");
        var collection = new Collection(name);
        collection.MarkClean();

        group.Collections.Add(collection);
        group.SelectedCollection = collection;
        RaiseActiveCollectionChanged();
        return collection;
    }

    /// <summary>首次运行：默认分组放 8 个系统自带应用，换电脑不会因路径失效。</summary>
    public void Seed()
    {
        var group = new CollectionGroup("标签页 1");
        var system = new Collection(SystemDefaultCatalog.CollectionName);

        foreach (var item in SystemDefaultCatalog.CreateItems())
            system.Items.Add(item);

        system.MarkClean();

        group.Collections.Add(system);
        group.SelectedCollection = system;

        Groups.Add(group);
        SelectedGroup = group;
    }

    /// <summary>配置存在但分组为空：只给一个空结构，不重新塞系统应用，尊重用户清空的选择。</summary>
    public void SeedEmpty()
    {
        var group = new CollectionGroup("标签页 1");
        var empty = new Collection(SystemDefaultCatalog.CollectionName);
        empty.MarkClean();

        group.Collections.Add(empty);
        group.SelectedCollection = empty;

        Groups.Add(group);
        SelectedGroup = group;
    }

    /// <summary>手动“恢复默认分组”：只替换当前标签页，其他标签页保持不变。</summary>
    public Collection ResetSelectedGroupToSystemDefaults()
    {
        var group = SelectedGroup ?? AddGroup("标签页 1");

        group.Collections.Clear();
        var system = new Collection(SystemDefaultCatalog.CollectionName);
        foreach (var item in SystemDefaultCatalog.CreateItems())
            system.Items.Add(item);

        system.MarkDirty();

        group.Collections.Add(system);
        group.SelectedCollection = system;
        SelectedGroup = group;

        RaiseActiveCollectionChanged();
        return system;
    }

    /// <summary>保存/加载完成后把所有分组和全局状态标记为已保存。</summary>
    public void MarkAllClean()
    {
        foreach (var group in Groups)
        {
            foreach (var collection in group.Collections)
                collection.MarkClean();
        }

        MarkGlobalClean();
    }

    public void MarkGlobalDirty()
    {
        if (_globalDirty) return;

        _globalDirty = true;
        OnPropertyChanged(nameof(GlobalDirty));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    public void MarkGlobalClean()
    {
        _globalSavedSettings = Global.Snapshot();

        if (!_globalDirty) return;

        _globalDirty = false;
        OnPropertyChanged(nameof(GlobalDirty));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>丢弃全局项的未保存修改。</summary>
    public void RestoreGlobalSnapshot()
    {
        Global.CopyFrom(_globalSavedSettings);
        _globalDirty = false;
        OnPropertyChanged(nameof(GlobalDirty));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    private void OnGlobalPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GlobalSettings.DisplayRefreshRate) or
            nameof(GlobalSettings.RefreshRateNote) or
            nameof(GlobalSettings.HighRefreshHint) or
            nameof(GlobalSettings.IsHighRefresh))
            return;

        MarkGlobalDirty();
    }

    private void OnGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (CollectionGroup old in e.OldItems)
                old.PropertyChanged -= OnGroupPropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (CollectionGroup added in e.NewItems)
                added.PropertyChanged += OnGroupPropertyChanged;
        }

        OnPropertyChanged(nameof(GroupCount));
    }

    private void OnGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CollectionGroup.SelectedCollection))
            RaiseActiveCollectionChanged();
    }

    private void RaiseActiveCollectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCollection));
        OnPropertyChanged(nameof(ActiveCollection));
        OnPropertyChanged(nameof(ActiveCollectionId));
        OnPropertyChanged(nameof(Dock));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }
}
