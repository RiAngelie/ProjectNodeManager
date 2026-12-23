using Microsoft.UI.Dispatching;
using System.Collections.ObjectModel;
using System.IO;

namespace ProjectNodeManager;

public sealed class MainViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private WorkspaceStore _store;
    private AppSettings _settings;
    private Project? _currentProject;
    private NodeItem? _selectedNode;
    private int _tabIndex;
    private string _searchQuery = "";
    private string _projectQuery = "";
    private readonly List<Project> _matchedProjects = new();
    private bool _isProjectDialogOpen;
    private bool _isNodeDialogOpen;
    private bool _isFolderDialogOpen;
    private bool _isRenameDialogOpen;
    private bool _isSettingsDialogOpen;
    private bool _isEditNodeDialogOpen;
    private bool _isEditProjectDialogOpen;
    private bool _isAttachmentFolderDialogOpen;
    private string _renameDialogTitle = "重命名";
    private string _renameDialogHint = "";

    public ObservableCollection<WorkspaceItem> RootItems { get; } = new();
    public ObservableCollection<TreeRow> TreeRows { get; } = new();
    public ObservableCollection<NodeItem> Nodes { get; } = new();
    public ObservableCollection<AttachmentGroup> AttachmentGroups { get; } = new();

    public MainViewModel()
    {
        _settings = AppSettingsStore.Load();
        _store = CreateStore(_settings.WorkspaceRoot, out var warning);
        StartupWarning = warning;

        // 记录实际可用的工作区，避免下次启动再次失败
        if (!string.Equals(_settings.WorkspaceRoot, _store.RootPath, StringComparison.OrdinalIgnoreCase))
        {
            _settings.WorkspaceRoot = _store.RootPath;
            _settings.LastProjectPath = "";
            AppSettingsStore.Save(_settings);
        }

        ReloadWorkspace(_settings.LastProjectPath);
    }

    /// <summary>启动时工作区不可用而回退的提示，供主窗口延后展示。</summary>
    public string? StartupWarning { get; }

    private static WorkspaceStore CreateStore(string root, out string? warning)
    {
        warning = null;

        if (WorkspaceStore.TryCreate(root, out var store, out var error) && store != null)
            return store;

        AppLog.Error($"工作区不可用，尝试回退：{root}；{error}");

        var fallback = AppSettingsStore.DefaultWorkspaceRoot;
        if (WorkspaceStore.TryCreate(fallback, out store, out var fallbackError) && store != null)
        {
            warning = $"无法打开原工作区：\n{root}\n原因：{error}\n\n已切换到默认目录：\n{fallback}";
            return store;
        }

        var lastResort = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "案卷", "工作文档");
        if (WorkspaceStore.TryCreate(lastResort, out store, out _) && store != null)
        {
            warning = $"原工作区不可用：\n{root}\n原因：{error}\n" +
                      $"默认目录也不可用：{fallbackError}\n\n已切换到：\n{lastResort}";
            return store;
        }

        throw new InvalidOperationException($"无法创建任何工作区目录：{lastResort}");
    }

    /* ---------------- 工作区 ---------------- */

    public string WorkspaceRoot => _store.RootPath;

    public string WorkspaceSummary => $"{CountProjects(RootItems)} 个项目";

    public bool HasWorkspaceItems => RootItems.Count > 0;

    /// <summary>重新扫描磁盘，重建整个工作区视图。</summary>
    public void ReloadWorkspace(string? selectPath = null)
    {
        var expanded = CollectExpandedPaths();
        RootItems.Clear();
        foreach (var item in _store.Load()) RootItems.Add(item);

        // 不再默认展开全部文件夹，只恢复用户上次的展开状态，避免一次性生成海量视觉元素。
        if (expanded.Count > 0) RestoreExpanded(RootItems, expanded);

        SelectNode(null);
        CurrentProject = (selectPath == null ? null : FindProject(RootItems, selectPath))
                         ?? FindFirstProject(RootItems);
        if (_currentProject != null) ExpandAncestors(_currentProject);

        RebuildTree();
        ApplyFilter();
        RefreshStats();
        PersistSelection();
        StartBackgroundScan();

        Raise(nameof(HasWorkspaceItems));
        Raise(nameof(WorkspaceRoot));
        Raise(nameof(WorkspaceSummary));
    }

    public bool SetWorkspaceRoot(string root, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(root))
        {
            error = "请填写工作区根目录";
            return false;
        }

        if (!WorkspaceStore.TryCreate(root, out var store, out error) || store == null)
            return false;

        try
        {
            var settings = AppSettingsStore.Load();
            settings.WorkspaceRoot = store.RootPath;
            settings.LastProjectPath = "";
            AppSettingsStore.Save(settings);

            _settings = settings;
            _store = store;
            ReloadWorkspace(null);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error("切换工作区失败", ex);
            return false;
        }
    }

    private void PersistSelection()
    {
        var path = _currentProject?.FullPath ?? "";
        if (string.Equals(_settings.LastProjectPath, path, StringComparison.OrdinalIgnoreCase)) return;
        _settings.LastProjectPath = path;
        AppSettingsStore.Save(_settings);
    }

    private HashSet<string> CollectExpandedPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpanded(RootItems, set);
        return set;
    }

    private static void CollectExpanded(IEnumerable<WorkspaceItem> items, HashSet<string> set)
    {
        foreach (var item in items)
        {
            if (item is not FolderNode folder) continue;
            if (folder.IsExpanded) set.Add(folder.FullPath);
            CollectExpanded(folder.Children, set);
        }
    }

    private static void RestoreExpanded(IEnumerable<WorkspaceItem> items, HashSet<string> set)
    {
        foreach (var item in items)
        {
            if (item is not FolderNode folder) continue;
            folder.IsExpanded = set.Contains(folder.FullPath);
            RestoreExpanded(folder.Children, set);
        }
    }

    private static Project? FindProject(IEnumerable<WorkspaceItem> items, string path)
    {
        foreach (var item in items)
        {
            if (item is Project project &&
                string.Equals(project.FullPath, path, StringComparison.OrdinalIgnoreCase))
                return project;
            if (item is FolderNode folder)
            {
                var nested = FindProject(folder.Children, path);
                if (nested != null) return nested;
            }
        }
        return null;
    }

    private static Project? FindFirstProject(IEnumerable<WorkspaceItem> items)
    {
        foreach (var item in items)
        {
            if (item is Project project) return project;
            if (item is FolderNode folder)
            {
                var nested = FindFirstProject(folder.Children);
                if (nested != null) return nested;
            }
        }
        return null;
    }

    /* ---------------- 后台扫描 ---------------- */

    private CancellationTokenSource? _scanCts;
    private bool _isScanning;
    private string _scanStatusText = "";

    public bool IsScanning => _isScanning;
    public string ScanStatusText => _scanStatusText;

    private void SetScanState(bool scanning, string text)
    {
        if (_isScanning == scanning && _scanStatusText == text) return;
        _isScanning = scanning;
        _scanStatusText = text;
        Raise(nameof(IsScanning));
        Raise(nameof(ScanStatusText));
        Raise(nameof(TreeCountText));
    }

    /// <summary>在后台扫描当前项目的全部节点，逐节点把结果应用回 UI 并更新进度。</summary>
    private void StartBackgroundScan()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        _ = ScanProjectAsync(_scanCts.Token);
    }

    private async Task ScanProjectAsync(CancellationToken token)
    {
        var nodes = _currentProject?.Nodes.ToList() ?? new List<NodeItem>();

        if (nodes.Count == 0)
        {
            SetScanState(false, "");
            return;
        }

        SetScanState(true, $"正在扫描附件 0/{nodes.Count}…");
        var done = 0;

        foreach (var node in nodes)
        {
            if (token.IsCancellationRequested) return;

            NodeScanResult result;
            try
            {
                result = await Task.Run(() => DiskScan.ScanNode(node.FolderPath, node), token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error($"扫描节点附件失败：{node.FolderPath}", ex);
                done++;
                continue;
            }

            if (token.IsCancellationRequested) return;
            done++;

            void Apply()
            {
                node.ApplyScan(result);
                SetScanState(true, $"正在扫描附件 {done}/{nodes.Count}…");
            }

            _dispatcher.TryEnqueue(Apply);
        }

        if (token.IsCancellationRequested) return;

        void Finish()
        {
            SetScanState(false, "");
            RefreshStats();
            ApplyFilter();
            RebuildTree();
        }

        _dispatcher.TryEnqueue(Finish);
    }

    /// <summary>选中节点后仅扫描该节点，避免在 UI 线程递归读盘。</summary>
    private async void RefreshNodeAsync(NodeItem node)
    {
        try
        {
            var result = await Task.Run(() => DiskScan.ScanNode(node.FolderPath, node))
                .ConfigureAwait(false);

            void Apply()
            {
                node.ApplyScan(result);
                RefreshStats();
            }

            _dispatcher.TryEnqueue(Apply);
        }
        catch (Exception ex)
        {
            AppLog.Error($"读取节点附件失败：{node.FolderPath}", ex);
        }
    }

    /* ---------------- 选中项目 ---------------- */

    public Project? CurrentProject
    {
        get => _currentProject;
        private set
        {
            if (ReferenceEquals(_currentProject, value)) return;
            _currentProject = value;
            Raise();
            Raise(nameof(HasProject));
            Raise(nameof(HasNoProject));
            Raise(nameof(BreadcrumbFolder));
            Raise(nameof(BreadcrumbName));
        }
    }

    public bool HasProject => _currentProject != null;
    public bool HasNoProject => _currentProject == null;

    public string BreadcrumbFolder => _currentProject?.FolderPathDisplay ?? "工作空间";
    public string BreadcrumbName => _currentProject?.Name ?? "未选择项目";

    public void SelectProject(Project project)
    {
        ExpandAncestors(project);
        SelectNode(null);
        CurrentProject = project;
        SetTab(0);
        RebuildTree();
        ApplyFilter();
        RefreshStats();
        PersistSelection();
        StartBackgroundScan();
    }

    private static void ExpandAncestors(WorkspaceItem item)
    {
        for (var folder = item.Parent; folder != null; folder = folder.Parent)
            folder.IsExpanded = true;
    }

    /* ---------------- 流转图中选中的节点 ---------------- */

    public NodeItem? SelectedNode
    {
        get => _selectedNode;
        private set
        {
            if (ReferenceEquals(_selectedNode, value)) return;
            _selectedNode = value;
            Raise();
            Raise(nameof(HasSelectedNode));
            Raise(nameof(HasNoSelectedNode));
        }
    }

    public bool HasSelectedNode => _selectedNode != null;
    public bool HasNoSelectedNode => _selectedNode == null;

    /// <summary>选中流转图中的节点，取消其它节点的选中与批量模式。</summary>
    public void SelectNode(NodeItem? node)
    {
        if (ReferenceEquals(_selectedNode, node))
        {
            if (node != null)
            {
                node.IsSelected = true;
                RefreshNodeAsync(node);
            }
            return;
        }

        if (_selectedNode != null)
        {
            _selectedNode.IsSelected = false;
            _selectedNode.IsBatchMode = false;
        }

        SelectedNode = node;
        if (node != null)
        {
            node.IsSelected = true;
            RefreshNodeAsync(node);
        }
    }

    /* ---------------- 目录树：文件夹 + 项目 ---------------- */

    public void RebuildTree()
    {
        TreeRows.Clear();
        _matchedProjects.Clear();
        foreach (var item in RootItems) AddTreeRow(item, 0);
        Raise(nameof(TreeCountText));
        Raise(nameof(HasNoProjectSearchResult));
    }

    private void AddTreeRow(WorkspaceItem item, int level)
    {
        var padding = 10 + level * 18;

        if (item is FolderNode folder)
        {
            // 搜索项目时只保留包含匹配项目的文件夹，并强制展开
            if (IsProjectSearching && !FolderContainsMatch(folder)) return;

            TreeRows.Add(new TreeRow
            {
                Level = level,
                Title = folder.Name,
                CountText = folder.Children.Count.ToString(),
                IsFolder = true,
                IsExpanded = folder.IsExpanded || IsProjectSearching,
                Folder = folder,
                Indent = padding
            });
            if (!folder.IsExpanded && !IsProjectSearching) return;
            foreach (var child in folder.Children) AddTreeRow(child, level + 1);
            return;
        }

        if (item is Project project)
        {
            if (!MatchesProject(project)) return;

            _matchedProjects.Add(project);
            TreeRows.Add(new TreeRow
            {
                Level = level,
                Title = project.Name,
                IndexText = project.IndexLabel,
                CountText = project.Nodes.Count.ToString(),
                IsSelected = ReferenceEquals(project, CurrentProject),
                Project = project,
                Folder = project.Parent,
                Indent = padding
            });
        }
    }

    public void ToggleExpanded(TreeRow row)
    {
        if (row.Folder == null) return;
        // 搜索状态下文件夹强制展开，点击不改变原有展开记忆
        if (IsProjectSearching) return;
        row.Folder.IsExpanded = !row.Folder.IsExpanded;
        RebuildTree();
    }

    public string TreeCountText => IsScanning
        ? ScanStatusText
        : IsProjectSearching
            ? $"{_matchedProjects.Count} 个匹配"
            : $"{CountProjects(RootItems)} 个项目";

    private static int CountProjects(IEnumerable<WorkspaceItem> items)
        => items.Sum(item => item is Project ? 1 : item is FolderNode folder ? CountProjects(folder.Children) : 0);

    /* ---------------- 标签页 ---------------- */

    public int TabIndex => _tabIndex;
    public bool IsTimelineTab => _tabIndex == 0;
    public bool IsFilesTab => _tabIndex == 1;
    public bool IsInfoTab => _tabIndex == 2;

    public void SetTab(int index)
    {
        if (_tabIndex == index) return;
        _tabIndex = index;
        Raise(nameof(TabIndex));
        Raise(nameof(IsTimelineTab));
        Raise(nameof(IsFilesTab));
        Raise(nameof(IsInfoTab));

        // 「全部附件」页只在真正切换过去时构建，避免启动时无谓开销
        if (index == 1)
        {
            RebuildAttachmentGroups();
            Raise(nameof(FilterText));
        }
    }

    /* ---------------- 搜索 ---------------- */

    public string SearchQuery => _searchQuery;

    public bool HasFilter => !string.IsNullOrWhiteSpace(_searchQuery);

    public string FilterText => $"筛选 “{_searchQuery.Trim()}” · {Nodes.Count} 个节点";

    public void SetSearch(string query)
    {
        _searchQuery = query ?? "";
        Raise(nameof(SearchQuery));
        Raise(nameof(HasFilter));
        ApplyFilter();
    }

    public void ApplyFilter()
    {
        Nodes.Clear();
        if (_currentProject != null)
        {
            foreach (var node in _currentProject.Nodes.OrderBy(n => n.Index))
                if (MatchesNode(node))
                    Nodes.Add(node);
        }

        for (var i = 0; i < Nodes.Count; i++)
            Nodes[i].IsFlowLast = i == Nodes.Count - 1;

        if (_selectedNode != null && !Nodes.Contains(_selectedNode))
            SelectNode(null);

        if (IsFilesTab) RebuildAttachmentGroups();
        Raise(nameof(FilterText));
        Raise(nameof(HasFilter));
        Raise(nameof(HasNoNodes));
    }

    public bool HasNoNodes => Nodes.Count == 0;

    public bool HasNoAttachmentGroups => AttachmentGroups.Count == 0;

    private bool MatchesNode(NodeItem node)
    {
        var query = _searchQuery.Trim();
        if (query.Length == 0) return true;

        var text = $"{node.Name} {node.Date} {node.StatusText} {node.Note} {node.Folder}";
        if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;

        // 搜索走扫描阶段建立的内存文件名索引，不再递归磁盘。
        return node.FileIndex.Any(view => view.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildAttachmentGroups()
    {
        AttachmentGroups.Clear();
        if (_currentProject == null) return;

        var query = _searchQuery.Trim();
        foreach (var node in _currentProject.Nodes.OrderBy(n => n.Index))
        {
            var nodeMatches = MatchesNode(node);
            var views = node.FileIndex
                .Where(view => nodeMatches || query.Length == 0 ||
                               view.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (views.Count == 0) continue;

            var group = new AttachmentGroup { Folder = node.Folder, NodeName = node.Name };
            foreach (var view in views) group.Files.Add(view);
            AttachmentGroups.Add(group);
        }

        Raise(nameof(HasNoAttachmentGroups));
    }

    /* ---------------- 搜索项目 ---------------- */

    public bool IsProjectSearching => !string.IsNullOrWhiteSpace(_projectQuery);

    public bool HasNoProjectSearchResult => IsProjectSearching && _matchedProjects.Count == 0;

    /// <summary>搜索命中的第一个项目，供回车直接打开。</summary>
    public Project? FirstProjectSearchResult => _matchedProjects.FirstOrDefault();

    public void SetProjectSearch(string query)
    {
        var value = query ?? "";
        if (_projectQuery == value) return;
        _projectQuery = value;
        Raise(nameof(IsProjectSearching));
        RebuildTree();
    }

    /// <summary>项目名 / 项目编号 / 文件夹名（含序号）任一包含关键词即视为匹配。</summary>
    private bool MatchesProject(Project project)
    {
        var query = _projectQuery.Trim();
        if (query.Length == 0) return true;

        var text = $"{project.Name} {project.Code} {project.FolderName}";
        return text.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private bool FolderContainsMatch(FolderNode folder)
        => folder.Children.Any(child => child switch
        {
            Project project => MatchesProject(project),
            FolderNode nested => FolderContainsMatch(nested),
            _ => false
        });

    /* ---------------- 统计 ---------------- */

    public int NodeCount => _currentProject?.Nodes.Count ?? 0;
    public int FileCount => _currentProject?.FileCount ?? 0;
    public string FileCountText => FileCount.ToString();
    public string FilledText => $"{_currentProject?.FilledCount ?? 0} / {NodeCount}";
    public string TotalSizeText => _currentProject?.TotalSizeText ?? "0 B";

    public double FilledPercent => NodeCount == 0
        ? 0
        : Math.Round((_currentProject?.FilledCount ?? 0) * 100.0 / NodeCount);

    public string RailFilledText => $"{_currentProject?.FilledCount ?? 0} 个已填写状态";
    public string RailPendingText => $"{Math.Max(0, NodeCount - (_currentProject?.FilledCount ?? 0))} 个待补充";
    public string RailCountText => $"{_currentProject?.FilledCount ?? 0} / {NodeCount}";

    public void RefreshStats()
    {
        Raise(nameof(NodeCount));
        Raise(nameof(FileCount));
        Raise(nameof(FileCountText));
        Raise(nameof(FilledText));
        Raise(nameof(TotalSizeText));
        Raise(nameof(FilledPercent));
        Raise(nameof(RailFilledText));
        Raise(nameof(RailPendingText));
        Raise(nameof(RailCountText));
        Raise(nameof(CurrentProject));
        Raise(nameof(BreadcrumbFolder));
        Raise(nameof(BreadcrumbName));
        Raise(nameof(TreeCountText));
        Raise(nameof(WorkspaceSummary));
    }

    /* ---------------- 弹窗状态 ---------------- */

    public bool IsProjectDialogOpen
    {
        get => _isProjectDialogOpen;
        set { _isProjectDialogOpen = value; Raise(); }
    }

    public bool IsNodeDialogOpen
    {
        get => _isNodeDialogOpen;
        set { _isNodeDialogOpen = value; Raise(); }
    }

    public bool IsFolderDialogOpen
    {
        get => _isFolderDialogOpen;
        set { _isFolderDialogOpen = value; Raise(); }
    }

    public bool IsRenameDialogOpen
    {
        get => _isRenameDialogOpen;
        set { _isRenameDialogOpen = value; Raise(); }
    }

    public bool IsSettingsDialogOpen
    {
        get => _isSettingsDialogOpen;
        set { _isSettingsDialogOpen = value; Raise(); }
    }

    public bool IsEditNodeDialogOpen
    {
        get => _isEditNodeDialogOpen;
        set { _isEditNodeDialogOpen = value; Raise(); }
    }

    public bool IsEditProjectDialogOpen
    {
        get => _isEditProjectDialogOpen;
        set { _isEditProjectDialogOpen = value; Raise(); }
    }

    public bool IsAttachmentFolderDialogOpen
    {
        get => _isAttachmentFolderDialogOpen;
        set { _isAttachmentFolderDialogOpen = value; Raise(); }
    }

    public string RenameDialogTitle
    {
        get => _renameDialogTitle;
        set { _renameDialogTitle = value; Raise(); }
    }

    public string RenameDialogHint
    {
        get => _renameDialogHint;
        set { _renameDialogHint = value; Raise(); }
    }

    /* ---------------- 新建文件夹 / 项目 / 节点 ---------------- */

    public FolderNode AddFolder(FolderNode? parent, string name)
    {
        var folder = _store.CreateFolder(parent, name);
        ReloadWorkspace(_currentProject?.FullPath);
        return folder;
    }

    public Project AddProject(FolderNode? parent, string name, string description)
    {
        var created = _store.CreateProject(parent, name, description);
        ReloadWorkspace(created.FullPath);
        return CurrentProject ?? created;
    }

    public NodeItem AddNode(Project project, string name, string date, string status, string note)
    {
        var node = _store.CreateNode(project, name, date, status, note);
        if (!ReferenceEquals(project, _currentProject)) CurrentProject = project;
        ApplyFilter();
        RefreshStats();
        RebuildTree();
        return node;
    }

    /* ---------------- 拖拽移动 ---------------- */

    /// <summary>判断文件夹 / 项目能否拖到目标文件夹（不能拖到自己或自己的子目录、不能原地拖放）。</summary>
    public bool CanMoveWorkspaceItem(WorkspaceItem item, FolderNode? target)
    {
        var itemPath = item.FullPath.TrimEnd(Path.DirectorySeparatorChar);
        var targetPath = (target?.FullPath ?? _settings.WorkspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar);
        var parentPath = (Path.GetDirectoryName(itemPath) ?? "").TrimEnd(Path.DirectorySeparatorChar);

        if (string.Equals(parentPath, targetPath, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(itemPath, targetPath, StringComparison.OrdinalIgnoreCase)) return false;
        if (targetPath.StartsWith(itemPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public string? MoveWorkspaceItem(WorkspaceItem item, FolderNode? target)
    {
        if (!CanMoveWorkspaceItem(item, target)) return "不能移动到该位置";

        try
        {
            var currentPath = _currentProject?.FullPath;
            var newPath = _store.MoveWorkspaceItem(item, target);
            var select = item is Project ? newPath : RemapPath(currentPath, item.FullPath, newPath);
            ReloadWorkspace(select);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>把附件树中的文件 / 文件夹移动到另一个文件夹。</summary>
    public string? MoveAttachmentItem(AttachmentItem item, AttachmentItem targetFolder)
    {
        if (!targetFolder.IsDirectory) return "只能移动到文件夹";

        var itemPath = item.FullPath.TrimEnd(Path.DirectorySeparatorChar);
        var targetPath = targetFolder.FullPath.TrimEnd(Path.DirectorySeparatorChar);
        var parentPath = (Path.GetDirectoryName(itemPath) ?? "").TrimEnd(Path.DirectorySeparatorChar);

        if (string.Equals(parentPath, targetPath, StringComparison.OrdinalIgnoreCase)) return "已在目标文件夹中";
        if (string.Equals(itemPath, targetPath, StringComparison.OrdinalIgnoreCase)) return "不能移动到自身";
        if (targetPath.StartsWith(itemPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return "不能移动到自己的子文件夹";

        try
        {
            _store.MoveAttachment(item, targetPath);
            item.Owner?.RefreshFromDisk();
            RefreshStats();
            ApplyFilter();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /* ---------------- 重命名 ---------------- */

    public string? RenameFolder(FolderNode folder, string newName)
    {
        try
        {
            var oldPath = folder.FullPath;
            var newPath = _store.RenameFolder(folder, newName);
            var select = RemapPath(_currentProject?.FullPath, oldPath, newPath);
            ReloadWorkspace(select);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string? RenameProject(Project project, string newName)
    {
        try
        {
            var newPath = _store.RenameProject(project, newName);
            project.Name = newName;
            project.FullPath = newPath;
            ReloadWorkspace(newPath);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string? RenameNode(NodeItem node, string newName)
    {
        if (_currentProject == null) return "未选择项目";
        try
        {
            _store.RenameNode(_currentProject, node, newName);
            ApplyFilter();
            RefreshStats();
            RebuildTree();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>修改节点信息（名称 / 日期 / 状态 / 备注），名称变化同步磁盘文件夹。</summary>
    public string? UpdateNode(NodeItem node, string name, string date, string status, string note)
    {
        if (_currentProject == null) return "未选择项目";
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return "节点名称不能为空";

        try
        {
            _store.UpdateNode(_currentProject, node, trimmed, date.Trim(), status.Trim(), note.Trim());
            node.IsSelected = true;
            ApplyFilter();
            RefreshStats();
            RebuildTree();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>修改项目信息（名称 / 编号 / 创建日期 / 说明），名称变化同步磁盘文件夹。</summary>
    public string? UpdateProject(string name, string code, string description, string createdAt)
    {
        if (_currentProject == null) return "未选择项目";
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return "项目名称不能为空";

        try
        {
            SelectNode(null);
            var target = _store.UpdateProject(_currentProject, trimmed, code.Trim(),
                description.Trim(), createdAt.Trim());
            ReloadWorkspace(target);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /* ---------------- 附件批量选择 ---------------- */

    public void SetBatchMode(NodeItem node, bool on) => node.IsBatchMode = on;

    public void SetAllEntriesSelected(NodeItem node, bool selected)
    {
        if (selected) node.SelectAllEntries();
        else node.ClearSelection();
    }

    /// <summary>在节点当前目录下新建附件文件夹，成功时返回新路径。</summary>
    public string? CreateAttachmentFolder(NodeItem node, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;

        var path = _store.CreateNodeFolder(node, trimmed);
        node.ExpandTo(path);
        node.SelectFolderPath(path);
        RefreshStats();
        return path;
    }

    /// <summary>把附件树中被勾选的条目批量移到回收站，返回实际删除数量，失败原因写入 error。</summary>
    public int DeleteSelectedEntries(NodeItem node, out string error)
    {
        error = "";
        // 父目录已选中时不再重复处理其子项
        var items = CollectSelected(node.VisibleEntries)
            .OrderBy(item => item.FullPath.Length)
            .ToList();

        var deleted = 0;
        var removed = new List<string>();
        foreach (var item in items)
        {
            if (removed.Any(path =>
                    item.FullPath.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (!RecycleBin.Delete(item.FullPath, out var reason))
            {
                if (error.Length == 0) error = reason;
                AppLog.Warn($"批量删除失败：{item.FullPath}；{reason}");
                continue;
            }

            node.LeaveFolderOfPath(item.FullPath);
            deleted++;
            removed.Add(item.FullPath);
        }

        node.IsBatchMode = false;
        node.RefreshFromDisk();
        RefreshStats();
        ApplyFilter();
        return deleted;
    }

    private static IEnumerable<AttachmentItem> CollectSelected(IEnumerable<AttachmentItem> items)
    {
        foreach (var item in items)
        {
            if (item.IsBatchSelected) yield return item;
            foreach (var nested in CollectSelected(item.Children))
                yield return nested;
        }
    }

    /// <summary>重命名节点内的文件或目录（附件列表中的条目）。</summary>
    public string? RenameAttachmentAt(string path, bool isDirectory, string newName)
    {
        try
        {
            var owner = FindNodeByPath(path);
            var item = new AttachmentItem
            {
                Name = Path.GetFileName(path),
                FullPath = path,
                IsDirectory = isDirectory,
                Owner = owner
            };
            _store.RenameAttachment(item, newName);
            if (isDirectory) owner?.ResetFolder();
            else owner?.RefreshFromDisk();
            RefreshStats();
            ApplyFilter();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string? RenameAttachment(AttachmentItem item, string newName)
        => RenameAttachmentAt(item.FullPath, item.IsDirectory, newName);

    private static string? RemapPath(string? path, string oldPrefix, string newPrefix)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (string.Equals(path, oldPrefix, StringComparison.OrdinalIgnoreCase)) return newPrefix;
        if (path.StartsWith(oldPrefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return newPrefix + path[oldPrefix.Length..];
        return path;
    }

    /* ---------------- 删除（回收站） ---------------- */

    public bool DeleteFolder(FolderNode folder, out string error)
    {
        if (!_store.DeleteWorkspaceItem(folder.FullPath, out error)) return false;
        var keep = _currentProject?.FullPath;
        if (keep != null && IsUnder(keep, folder.FullPath)) keep = null;
        ReloadWorkspace(keep);
        return true;
    }

    public bool DeleteProject(Project project, out string error)
    {
        if (!_store.DeleteWorkspaceItem(project.FullPath, out error)) return false;
        var keep = _currentProject?.FullPath;
        if (keep != null && IsUnder(keep, project.FullPath)) keep = null;
        ReloadWorkspace(keep);
        return true;
    }

    public bool DeleteNode(NodeItem node, out string error)
    {
        error = "";
        if (_currentProject == null)
        {
            error = "未选择项目";
            return false;
        }

        if (!_store.DeleteNode(_currentProject, node, out error)) return false;

        _currentProject.Nodes.Remove(node);
        ApplyFilter();
        RefreshStats();
        RebuildTree();
        return true;
    }

    public bool DeleteAttachment(AttachmentItem item, out string error)
    {
        if (!_store.DeleteAttachment(item, out error)) return false;
        RefreshStats();
        ApplyFilter();
        return true;
    }

    public bool DeleteAttachmentAt(string path, out string error)
    {
        var owner = FindNodeByPath(path);
        if (!RecycleBin.Delete(path, out error)) return false;
        owner?.LeaveFolderOfPath(path);
        owner?.RefreshFromDisk();
        RefreshStats();
        ApplyFilter();
        return true;
    }

    private static bool IsUnder(string path, string parent)
        => string.Equals(path, parent, StringComparison.OrdinalIgnoreCase) ||
           path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private NodeItem? FindNodeByPath(string path)
        => _currentProject?.Nodes.FirstOrDefault(node =>
            !string.IsNullOrEmpty(node.FolderPath) && IsUnder(path, node.FolderPath));

    /* ---------------- 附件 ---------------- */

    public (int Files, int Folders) AddPaths(NodeItem node, IEnumerable<string> paths)
    {
        var result = _store.CopyInto(node, paths);
        if (result.Files + result.Folders > 0)
        {
            RefreshStats();
            ApplyFilter();
        }
        return result;
    }
}
