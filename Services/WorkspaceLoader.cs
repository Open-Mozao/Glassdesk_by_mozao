using GlassDesk.Models;

namespace GlassDesk.Services;

/// <summary>
/// 把配置文档还原成运行期的工作区（标签页 / 分组 / 条目），并异步补图标。
/// 新 schema 按 Collection 扁平数组还原标签页；旧 schema 首次启动迁移并保留旧应用列表。
/// </summary>
internal static class WorkspaceLoader
{
    public static Workspace Create(AppSettingsDocument? document)
    {
        var workspace = new Workspace();

        if (document is null)
        {
            workspace.Seed();
            workspace.MarkAllClean();
            return workspace;
        }

        if (document.IsLegacy)
            return CreateFromLegacy(document, workspace);

        if (document.Collections is null || document.Collections.Count == 0)
        {
            // 配置存在但用户删光了分组：给一个空结构，不再塞系统应用。
            workspace.SeedEmpty();
            workspace.MarkAllClean();
            return workspace;
        }

        return CreateFromCollections(document, workspace);
    }

    private static Workspace CreateFromCollections(AppSettingsDocument document, Workspace workspace)
    {
        var states = document.Collections
            .OrderBy(s => s.TabOrder)
            .ThenBy(s => s.CollectionOrder)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();

        var groupsByTab = new Dictionary<string, CollectionGroup>(StringComparer.Ordinal);
        var groupOrder = new List<CollectionGroup>();

        foreach (var state in states)
        {
            var tabKey = string.IsNullOrWhiteSpace(state.TabId)
                ? "name:" + state.TabName
                : state.TabId;

            if (!groupsByTab.TryGetValue(tabKey, out var group))
            {
                group = new CollectionGroup(
                    string.IsNullOrWhiteSpace(state.TabName) ? "标签页" : state.TabName,
                    string.IsNullOrWhiteSpace(state.TabId) ? null : state.TabId);

                groupsByTab[tabKey] = group;
                groupOrder.Add(group);
            }

            var collection = new Collection(
                string.IsNullOrWhiteSpace(state.Name) ? "分组" : state.Name,
                string.IsNullOrWhiteSpace(state.Id) ? null : state.Id);

            SettingsApplier.Apply(state.Settings ?? new CollectionDockState(), collection.Settings);
            AddItems(collection, state.Apps ?? state.Items ?? new List<ItemState>());
            collection.MarkClean();

            group.Collections.Add(collection);
        }

        foreach (var group in groupOrder)
        {
            if (group.Collections.Count == 0)
                group.Collections.Add(new Collection("默认分组"));

            group.SelectedCollection = group.Collections[0];
            workspace.Groups.Add(group);
        }

        SettingsApplier.ApplyGlobal(document.Global ?? new GlobalState(), workspace.Global);

        var active = workspace.Groups
            .SelectMany(g => g.Collections)
            .FirstOrDefault(c => string.Equals(c.Id, document.ActiveCollectionId, StringComparison.Ordinal));

        if (active is not null)
        {
            var owner = workspace.Groups.First(g => g.Collections.Contains(active));
            workspace.SelectedGroup = owner;
            owner.SelectedCollection = active;
        }
        else if (workspace.Groups.Count > 0)
        {
            workspace.SelectedGroup = workspace.Groups[0];
            workspace.SelectedGroup.SelectedCollection = workspace.SelectedGroup.Collections[0];
        }

        workspace.MarkAllClean();
        return workspace;
    }

    private static Workspace CreateFromLegacy(AppSettingsDocument document, Workspace workspace)
    {
        var groups = document.Workspace?.Groups;
        var legacyDock = document.Dock;

        if (groups is null || groups.Count == 0)
        {
            if (groups is null)
                workspace.Seed();
            else
                workspace.SeedEmpty();

            if (workspace.Groups.Count > 0 && workspace.Groups[0].Collections.Count > 0 && legacyDock is not null)
                SettingsApplier.Apply(legacyDock, workspace.Groups[0].Collections[0].Settings);

            if (legacyDock is not null)
                SettingsApplier.ApplyLegacyGlobal(legacyDock, workspace.Global);

            workspace.MarkAllClean();
            return workspace;
        }

        var firstCollection = true;

        foreach (var groupState in groups)
        {
            var group = new CollectionGroup(string.IsNullOrWhiteSpace(groupState.Name) ? "标签页" : groupState.Name);

            foreach (var collectionState in groupState.Collections)
            {
                var collection = new Collection(string.IsNullOrWhiteSpace(collectionState.Name) ? "分组" : collectionState.Name);

                if (firstCollection)
                {
                    if (legacyDock is not null)
                        SettingsApplier.Apply(legacyDock, collection.Settings);
                    firstCollection = false;
                }

                AddItems(collection, collectionState.Items ?? collectionState.Apps ?? new List<ItemState>());
                collection.MarkClean();
                group.Collections.Add(collection);
            }

            if (group.Collections.Count == 0)
                group.Collections.Add(new Collection("默认分组"));

            var index = Math.Clamp(groupState.SelectedCollectionIndex, 0, group.Collections.Count - 1);
            group.SelectedCollection = group.Collections[index];

            workspace.Groups.Add(group);
        }

        if (legacyDock is not null)
            SettingsApplier.ApplyLegacyGlobal(legacyDock, workspace.Global);

        var groupIndex = Math.Clamp(document.Workspace!.SelectedGroupIndex, 0, workspace.Groups.Count - 1);
        workspace.SelectedGroup = workspace.Groups[groupIndex];
        workspace.MarkAllClean();
        return workspace;
    }

    private static void AddItems(Collection collection, IEnumerable<ItemState> states)
    {
        foreach (var itemState in states)
        {
            if (string.IsNullOrWhiteSpace(itemState.SourcePath))
                continue;

            var item = new AppItem(itemState.SourcePath);
            item.DisplayName = string.IsNullOrWhiteSpace(itemState.DisplayName)
                ? item.DisplayName
                : itemState.DisplayName;
            item.TargetPath = itemState.TargetPath;
            item.Arguments = itemState.Arguments;
            item.AppUserModelId = itemState.AppUserModelId;
            item.IsSystemDefault = itemState.IsSystemDefault;

            if (!string.IsNullOrWhiteSpace(itemState.LaunchKind) &&
                Enum.TryParse<AppLaunchKind>(itemState.LaunchKind, out var savedKind))
                item.LaunchKind = savedKind;

            collection.Items.Add(item);
        }
    }

    /// <summary>后台补图标：路径失效的条目保留显示名，图标为空即占位首字母。</summary>
    public static async Task HydrateIconsAsync(Workspace workspace, ShellIconService shell)
    {
        foreach (var group in workspace.Groups)
        {
            foreach (var collection in group.Collections)
                await HydrateCollectionIconsAsync(collection, shell);
        }
    }

    public static async Task HydrateCollectionIconsAsync(Collection collection, ShellIconService shell)
    {
        foreach (var item in collection.Items)
        {
            if (item.Icon is not null) continue;

            try
            {
                var info = item.LaunchKind is AppLaunchKind.ShellFolder or AppLaunchKind.SystemExe
                    ? await shell.InspectSystemAsync(item)
                    : await shell.InspectAsync(item.SourcePath);

                if (!string.IsNullOrWhiteSpace(info.TargetPath))
                    item.TargetPath = info.TargetPath;
                else
                    item.TargetPath ??= info.TargetPath;
                item.Arguments ??= info.Arguments;
                item.LaunchKind = info.LaunchKind;
                item.AppUserModelId ??= info.AppUserModelId;
                item.Icon = info.Icon;

                // 启动类型定下来后做一次存在性检查（UWP 跳过）：
                // 目标丢了就标灰，但条目保留，用户不会被“静默消失”的图标骗到
                item.RefreshAvailability();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"图标补取失败 {item.SourcePath}：{ex.Message}");
            }
        }
    }
}
