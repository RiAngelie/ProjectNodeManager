using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace ProjectNodeManager;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Formats
{
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}

public enum NodeTone { Done, Active, Warning, Todo }

/// <summary>附件图标分类。模型只描述「是什么」，具体画刷由界面层按主题决定。</summary>
public enum AttachmentIconKind { Directory, Document, Pdf, Spreadsheet, Archive, Image, Other }

public enum ProjectState { Done, Active, Pending }

/* ==================== 工作空间树：文件夹 / 项目 ==================== */

public abstract class WorkspaceItem : ObservableObject
{
    private string _name = "";
    private bool _isExpanded;

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            Raise();
        }
    }

    /// <summary>磁盘上的完整路径。</summary>
    public string FullPath { get; set; } = "";

    public FolderNode? Parent { get; set; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Raise();
        }
    }
}

public sealed class FolderNode : WorkspaceItem
{
    public ObservableCollection<WorkspaceItem> Children { get; } = new();

    /// <summary>「交付项目 / 2026」这样的展示路径，用于面包屑。</summary>
    public string DisplayPath
    {
        get
        {
            var parts = new List<string>();
            for (var folder = this; folder != null; folder = folder.Parent)
                parts.Insert(0, folder.Name);
            return string.Join(" / ", parts);
        }
    }
}

/* ==================== 节点与附件 ==================== */

public sealed class AttachmentItem : ObservableObject
{
    private string _name = "";

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            Raise();
            Raise(nameof(Ext));
            Raise(nameof(IconText));
            Raise(nameof(SubText));
            Raise(nameof(IconKind));
        }
    }

    /// <summary>磁盘上的完整路径（文件或目录）。</summary>
    public string FullPath { get; set; } = "";

    public long Size { get; init; }
    public DateTime AddedAt { get; init; } = DateTime.Now;
    public bool IsDirectory { get; init; }

    public AttachmentItem? Parent { get; set; }
    public NodeItem? Owner { get; set; }

    private bool _isBatchSelected;

    /// <summary>批量选择模式下是否被勾选。</summary>
    public bool IsBatchSelected
    {
        get => _isBatchSelected;
        set
        {
            if (_isBatchSelected == value) return;
            _isBatchSelected = value;
            Raise();
            // 批量勾选期间挂起派生统计，避免每设一项都全树统计（O(n²)）。
            if (Owner is { IsSelectionNotifySuspended: false } owner)
                owner.RaiseSelectionDerived();
        }
    }

    /// <summary>所属节点是否处于批量选择模式。</summary>
    public bool IsBatchMode => Owner?.IsBatchMode ?? false;

    /// <summary>批量模式切换后刷新复选框可见性。</summary>
    public void RefreshBatchState() => Raise(nameof(IsBatchMode));

    /// <summary>文件夹下的子项（文件或子目录），构成附件树。</summary>
    public ObservableCollection<AttachmentItem> Children { get; } = new();

    public bool HasChildren => Children.Count > 0;

    private bool _isExpanded;

    /// <summary>树形结构中文件夹是否展开。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Raise();
            Owner?.SetExpandedPath(FullPath, value);
        }
    }

    public string Ext => IsDirectory ? "" : Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();

    public string IconText => IsDirectory || Ext.Length == 0
        ? ""
        : (Ext.Length > 4 ? Ext[..4].ToUpperInvariant() : Ext.ToUpperInvariant());

    public AttachmentIconKind IconKind => IsDirectory ? AttachmentIconKind.Directory : DetectIconKind(Ext);

    public string SubText => IsDirectory
        ? (Children.Count == 0 ? "文件夹" : $"文件夹 · {Children.Count} 项")
        : $"{Ext.ToUpperInvariant()} · {Formats.Size(Size)}";

    private static AttachmentIconKind DetectIconKind(string ext) => ext switch
    {
        "doc" or "docx" or "rtf" or "ppt" or "pptx" or "md" or "txt" => AttachmentIconKind.Document,
        "pdf" => AttachmentIconKind.Pdf,
        "xls" or "xlsx" or "csv" => AttachmentIconKind.Spreadsheet,
        "zip" or "rar" or "7z" or "log" => AttachmentIconKind.Archive,
        "png" or "jpg" or "jpeg" or "gif" or "webp" or "svg" => AttachmentIconKind.Image,
        _ => AttachmentIconKind.Other
    };
}

public sealed class NodeItem : ObservableObject
{
    private string _name = "";
    private string _date = "";
    private string _statusText = "";
    private string _note = "";
    private bool _isDragOver;
    private bool _isSelected;
    private bool _isBatchMode;
    private bool _isFlowLast;
    private string _uploadFolderPath = "";
    private readonly HashSet<string> _expandedPaths = new(StringComparer.OrdinalIgnoreCase);
    private List<AttachmentView> _fileIndex = new();
    private int _fileCount;
    private long _totalSize;
    private int _selectionNotifySuspend;

    public string Id { get; set; } = "";
    public int Index { get; set; }

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            Raise();
        }
    }

    public string Date
    {
        get => _date;
        set
        {
            if (_date == value) return;
            _date = value;
            Raise();
            Raise(nameof(DateText));
        }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText == value) return;
            _statusText = value;
            Raise();
            RaiseStatusDerived();
        }
    }

    public string Note
    {
        get => _note;
        set
        {
            if (_note == value) return;
            _note = value;
            Raise();
            Raise(nameof(HasNote));
        }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(_note);

    /// <summary>节点在项目内的子文件夹名，例如 02_需求评审。</summary>
    public string Folder { get; set; } = "";

    /// <summary>节点子文件夹的完整磁盘路径。</summary>
    public string FolderPath { get; set; } = "";

    /// <summary>节点附件的树形结构根节点（直接扫描磁盘）。</summary>
    public ObservableCollection<AttachmentItem> VisibleEntries { get; } = new();

    /// <summary>当前的上传目标文件夹；为空表示节点根目录。</summary>
    public AttachmentItem? CurrentFolder => FindFolder(VisibleEntries, _uploadFolderPath);

    /// <summary>当前上传目标目录；未选择子目录时即节点根目录。</summary>
    public string CurrentFolderPath =>
        !string.IsNullOrEmpty(_uploadFolderPath) && Directory.Exists(_uploadFolderPath)
            ? _uploadFolderPath
            : FolderPath;

    public string NumberText => Index.ToString("00");
    public string DateText => string.IsNullOrWhiteSpace(Date) ? "未填写日期" : Date;

    public NodeTone Tone => DetectTone(StatusText);

    public int TotalFileCount => _fileCount;
    public long TotalSizeBytes => _totalSize;
    public string FileCountText => _fileCount == 0 ? "暂无附件" : $"{_fileCount} 个附件";
    public string TotalSizeText => Formats.Size(_totalSize);
    public bool HasEntries => VisibleEntries.Count > 0;
    public bool IsInsideFolder => !string.Equals(CurrentFolderPath, FolderPath, StringComparison.OrdinalIgnoreCase);

    public string AttachmentPathText
    {
        get
        {
            var root = FolderPath.TrimEnd(Path.DirectorySeparatorChar);
            var current = CurrentFolderPath.TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(root, current, StringComparison.OrdinalIgnoreCase))
                return "节点根目录";

            var relative = current.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? current[(root.Length + 1)..]
                : "";
            return relative.Length == 0
                ? "节点根目录"
                : "根目录 / " + relative.Replace(Path.DirectorySeparatorChar, '/').Replace("/", " / ");
        }
    }

    public bool IsDragOver
    {
        get => _isDragOver;
        set
        {
            if (_isDragOver == value) return;
            _isDragOver = value;
            Raise();
        }
    }

    /// <summary>节点流转图中是否被选中（选中后下方显示附件）。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            Raise();
        }
    }

    /// <summary>是否为流转图的最后一个节点（用于隐藏尾部箭头）。</summary>
    public bool IsFlowLast
    {
        get => _isFlowLast;
        set
        {
            if (_isFlowLast == value) return;
            _isFlowLast = value;
            Raise();
        }
    }

    /// <summary>是否处于附件批量选择模式。</summary>
    public bool IsBatchMode
    {
        get => _isBatchMode;
        set
        {
            if (_isBatchMode == value) return;
            _isBatchMode = value;
            if (!value) ClearSelection();
            RefreshBatchStates(VisibleEntries);
            Raise();
            Raise(nameof(BatchDeleteText));
        }
    }

    public int SelectedCount => CountSelected(VisibleEntries);
    public bool HasSelection => SelectedCount > 0;
    public string SelectedCountText => $"已选择 {SelectedCount} 项";
    public string BatchDeleteText => SelectedCount == 0 ? "删除选中" : $"删除选中（{SelectedCount}）";

    public void ClearSelection()
    {
        _selectionNotifySuspend++;
        try { SetSelectedRecursive(VisibleEntries, false); }
        finally { _selectionNotifySuspend--; }
        RaiseSelectionDerived();
    }

    public void SelectAllEntries()
    {
        _selectionNotifySuspend++;
        try { SetSelectedRecursive(VisibleEntries, true); }
        finally { _selectionNotifySuspend--; }
        RaiseSelectionDerived();
    }

    /// <summary>批量勾选期间为 true，此时单个条目不再触发全树统计。</summary>
    public bool IsSelectionNotifySuspended => _selectionNotifySuspend > 0;

    private static int CountSelected(IEnumerable<AttachmentItem> items)
        => items.Sum(item => (item.IsBatchSelected ? 1 : 0) + CountSelected(item.Children));

    private static void SetSelectedRecursive(IEnumerable<AttachmentItem> items, bool selected)
    {
        foreach (var item in items)
        {
            item.IsBatchSelected = selected;
            SetSelectedRecursive(item.Children, selected);
        }
    }

    public void RaiseSelectionDerived()
    {
        Raise(nameof(SelectedCount));
        Raise(nameof(HasSelection));
        Raise(nameof(SelectedCountText));
        Raise(nameof(BatchDeleteText));
    }

    public string StatusLabel
        => string.IsNullOrWhiteSpace(StatusText) ? "未填写状态" : StatusText;

    /// <summary>仅供设计器预览填充统计值，运行时不调用。</summary>
    public void ApplyStatsForDesign(int fileCount, long totalSize)
    {
        _fileCount = fileCount;
        _totalSize = totalSize;
        Raise(nameof(TotalFileCount));
        Raise(nameof(TotalSizeBytes));
        Raise(nameof(TotalSizeText));
        Raise(nameof(FileCountText));
        Raise(nameof(HasEntries));
    }

    /// <summary>内存文件名索引：扫描时一并构建，搜索与「全部附件」直接复用，不再重复读取磁盘。</summary>
    public IReadOnlyList<AttachmentView> FileIndex => _fileIndex;

    /// <summary>从磁盘重新读取节点附件（一次遍历，同时得到附件树、统计与索引）。</summary>
    public void RefreshFromDisk() => ApplyScan(DiskScan.ScanNode(FolderPath, this));

    /// <summary>把扫描结果应用到界面（必须在 UI 线程调用）。</summary>
    public void ApplyScan(NodeScanResult result)
    {
        VisibleEntries.Clear();
        foreach (var entry in result.Entries)
            VisibleEntries.Add(entry);

        ApplyExpanded(VisibleEntries);

        if (!string.IsNullOrEmpty(_uploadFolderPath) && !Directory.Exists(_uploadFolderPath))
            _uploadFolderPath = "";

        _fileIndex = result.Files;
        _fileCount = result.FileCount;
        _totalSize = result.TotalSize;

        Raise(nameof(HasEntries));
        Raise(nameof(TotalFileCount));
        Raise(nameof(TotalSizeBytes));
        Raise(nameof(TotalSizeText));
        Raise(nameof(FileCountText));
        RaiseUploadTarget();
        RaiseSelectionDerived();
    }

    /// <summary>选择上传目标：文件夹本身，或文件所在目录。</summary>
    public void SelectFolder(AttachmentItem? item)
    {
        _uploadFolderPath = item switch
        {
            null => "",
            { IsDirectory: true } folder => folder.FullPath,
            _ => item.Parent?.FullPath ?? ""
        };
        RaiseUploadTarget();
    }

    public void SelectFolderPath(string path)
    {
        _uploadFolderPath = !string.IsNullOrEmpty(path) && Directory.Exists(path) ? path : "";
        RaiseUploadTarget();
    }

    public void EnterFolder(AttachmentItem folder)
    {
        if (folder.IsDirectory) SelectFolderPath(folder.FullPath);
    }

    /// <summary>上传目标回到节点根目录。</summary>
    public void LeaveFolder()
    {
        if (string.IsNullOrEmpty(_uploadFolderPath)) return;
        _uploadFolderPath = "";
        RaiseUploadTarget();
    }

    /// <summary>上传目标目录被删除时回到节点根目录。</summary>
    public void LeaveFolderOfPath(string path)
    {
        if (string.IsNullOrEmpty(_uploadFolderPath)) return;
        if (string.Equals(_uploadFolderPath, path, StringComparison.OrdinalIgnoreCase) ||
            _uploadFolderPath.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            _uploadFolderPath = "";
        }
    }

    public void ResetFolder()
    {
        _uploadFolderPath = "";
        RefreshFromDisk();
    }

    /// <summary>记住某个目录的展开状态，刷新后恢复。</summary>
    public void SetExpandedPath(string path, bool expanded)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (expanded) _expandedPaths.Add(path);
        else _expandedPaths.Remove(path);
    }

    /// <summary>展开到指定目录（含其所有上级目录）。</summary>
    public void ExpandTo(string path)
    {
        var root = FolderPath.TrimEnd(Path.DirectorySeparatorChar);
        if (string.IsNullOrEmpty(path) ||
            !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;

        var current = root;
        var relative = path[root.Length..].TrimStart(Path.DirectorySeparatorChar);
        var parts = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        _expandedPaths.Add(root);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            _expandedPaths.Add(current);
        }
        ApplyExpanded(VisibleEntries);
    }

    private void ApplyExpanded(IEnumerable<AttachmentItem> items)
    {
        foreach (var item in items)
        {
            if (!item.IsDirectory) continue;
            item.IsExpanded = _expandedPaths.Contains(item.FullPath);
            ApplyExpanded(item.Children);
        }
    }

    private static void RefreshBatchStates(IEnumerable<AttachmentItem> items)
    {
        foreach (var item in items)
        {
            item.RefreshBatchState();
            RefreshBatchStates(item.Children);
        }
    }

    private static AttachmentItem? FindFolder(IEnumerable<AttachmentItem> items, string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var item in items)
        {
            if (!item.IsDirectory) continue;
            if (string.Equals(item.FullPath, path, StringComparison.OrdinalIgnoreCase)) return item;
            var nested = FindFolder(item.Children, path);
            if (nested != null) return nested;
        }
        return null;
    }

    private void RaiseUploadTarget()
    {
        Raise(nameof(CurrentFolder));
        Raise(nameof(CurrentFolderPath));
        Raise(nameof(IsInsideFolder));
        Raise(nameof(AttachmentPathText));
    }

    private void RaiseStatusDerived()
    {
        Raise(nameof(Tone));
        Raise(nameof(StatusLabel));
    }

    private static NodeTone DetectTone(string status)
    {
        if (string.IsNullOrWhiteSpace(status)) return NodeTone.Todo;
        if (Contains(status, "风险", "延期", "阻塞", "滞后", "问题")) return NodeTone.Warning;
        if (Contains(status, "待开始", "未开始", "未启动", "计划")) return NodeTone.Todo;
        if (Contains(status, "进行", "待", "评审", "准备", "联调", "跟进", "协调")) return NodeTone.Active;
        if (Contains(status, "完成", "通过", "签署", "交付", "上线", "归档")) return NodeTone.Done;
        return NodeTone.Todo;
    }

    private static bool Contains(string text, params string[] keys)
        => keys.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
}

/* ==================== 项目 ==================== */

public sealed class Project : WorkspaceItem
{
    private string _code = "";
    private string _createdAt = "";
    private string _description = "";

    public string Code
    {
        get => _code;
        set
        {
            if (_code == value) return;
            _code = value;
            Raise();
            RaiseInfo();
        }
    }

    public string CreatedAt
    {
        get => _createdAt;
        set
        {
            if (_createdAt == value) return;
            _createdAt = value;
            Raise();
            RaiseInfo();
        }
    }

    public string Description
    {
        get => _description;
        set
        {
            if (_description == value) return;
            _description = value;
            Raise();
            RaiseInfo();
        }
    }

    public ObservableCollection<NodeItem> Nodes { get; } = new();

    /// <summary>项目信息改动后刷新「项目信息」页的键值对。</summary>
    public void RaiseInfo() => Raise(nameof(InfoPairs));

    public string FolderPathDisplay => Parent?.DisplayPath ?? "工作空间";

    /// <summary>项目文件夹的完整磁盘路径（内含 .archive.json、节点子文件夹与附件）。</summary>
    public string DocRoot => FullPath;

    public string FolderName => string.IsNullOrEmpty(FullPath)
        ? "01_" + Name
        : Path.GetFileName(FullPath.TrimEnd(Path.DirectorySeparatorChar));

    /// <summary>磁盘文件夹名中的序号前缀（支持多位，例如 100_）；与文件夹名称保持一致，无前缀时为空。</summary>
    public string IndexPrefix => WorkspaceNaming.GetIndexLabel(FolderName);

    /// <summary>项目树中显示的「01_」序号前缀。</summary>
    public string IndexLabel => IndexPrefix.Length == 0 ? "" : IndexPrefix + "_";

    public string ArchivePath => string.IsNullOrEmpty(FullPath)
        ? ProjectArchive.FileName
        : Path.Combine(FullPath, ProjectArchive.FileName);

    public int FileCount => Nodes.Sum(n => n.TotalFileCount);
    public long TotalSize => Nodes.Sum(n => n.TotalSizeBytes);
    public string TotalSizeText => Formats.Size(TotalSize);
    public int FilledCount => Nodes.Count(n => !string.IsNullOrWhiteSpace(n.StatusText));

    public ProjectState State
    {
        get
        {
            if (Nodes.Count == 0) return ProjectState.Pending;
            if (Nodes.All(n => n.Tone == NodeTone.Done)) return ProjectState.Done;
            if (Nodes.Any(n => n.Tone is NodeTone.Active or NodeTone.Warning)) return ProjectState.Active;
            return ProjectState.Pending;
        }
    }

    public string StateLabel => State switch
    {
        ProjectState.Done => "已完成",
        ProjectState.Active => "进行中",
        _ => "待启动"
    };

    public IReadOnlyList<KeyValue> InfoPairs => new List<KeyValue>
    {
        new("项目编号", Code),
        new("所在文件夹", FolderPathDisplay),
        new("创建日期", CreatedAt),
        new("节点数量", $"{Nodes.Count} 个"),
        new("附件数量", $"{FileCount} 个"),
        new("附件占用", TotalSizeText),
        new("项目文件夹", FolderName)
    };
}

/* ==================== 树行 / 附件视图 ==================== */

public sealed class TreeRow
{
    public int Level { get; init; }
    public string Title { get; init; } = "";

    /// <summary>项目行显示的「01_」序号前缀，与文件夹名称一致。</summary>
    public string IndexText { get; init; } = "";

    public string CountText { get; init; } = "";

    /// <summary>缩进宽度（像素），替代 WPF 的 Thickness。</summary>
    public double Indent { get; init; }

    public bool IsFolder { get; init; }
    public bool IsExpanded { get; init; }
    public bool IsSelected { get; init; }
    public FolderNode? Folder { get; init; }
    public Project? Project { get; init; }

    /// <summary>这一行对应的磁盘对象（文件夹或项目），用于拖拽移动。</summary>
    public WorkspaceItem? Item => (WorkspaceItem?)Project ?? Folder;
}

/// <summary>扫描结果中的只读文件视图。与界面上色无关，可在后台线程创建。</summary>
public sealed class AttachmentView
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string SubText { get; init; } = "";
    public string IconText { get; init; } = "";
    public string Ext { get; init; } = "";
    public bool IsDirectory { get; init; }
    public AttachmentIconKind IconKind { get; init; } = AttachmentIconKind.Other;
    public long Size { get; init; }
}

public sealed class AttachmentGroup
{
    public string Folder { get; init; } = "";
    public string NodeName { get; init; } = "";
    public string CountText => $"{Files.Count} 个附件";
    public ObservableCollection<AttachmentView> Files { get; } = new();
}

public sealed class KeyValue
{
    public KeyValue(string key, string value)
    {
        Key = key;
        Value = value;
    }

    public string Key { get; }
    public string Value { get; }
}
