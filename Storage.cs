using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProjectNodeManager;

/* ==================== 诊断日志 ==================== */

/// <summary>轻量级文件日志：记录被捕获的异常、启动/退出与扫描失败原因。</summary>
public static class AppLog
{
    private static readonly object Gate = new();

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "案卷", "logs");

    public static string LogFilePath => Path.Combine(LogDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN ", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var builder = new StringBuilder();
                builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                       .Append(' ').Append(level).Append(' ')
                       .Append(message);
                if (ex != null)
                {
                    builder.AppendLine();
                    builder.Append("        ").Append(ex.GetType().FullName).Append(": ").Append(ex.Message);
                    if (!string.IsNullOrEmpty(ex.StackTrace))
                        builder.AppendLine().Append(ex.StackTrace);
                    for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                        builder.AppendLine().Append("        --> ")
                               .Append(inner.GetType().FullName).Append(": ").Append(inner.Message);
                }
                File.AppendAllText(LogFilePath, builder + Environment.NewLine);
            }
        }
        catch
        {
            // 日志本身写入失败时不再抛出，避免掩盖原始异常
        }
    }
}

/* ==================== 目录命名 ==================== */

/// <summary>解析「序号_名称」形式的目录名，序号支持任意位数（100、1000…）。</summary>
public static class WorkspaceNaming
{
    private static readonly Regex IndexPrefixRegex = new(@"^(\d+)_", RegexOptions.Compiled);

    public static int? ParseIndex(string folderName)
    {
        if (string.IsNullOrEmpty(folderName)) return null;
        var match = IndexPrefixRegex.Match(folderName);
        return match.Success && int.TryParse(match.Groups[1].Value, out var index) ? index : null;
    }

    public static string GetIndexLabel(string folderName)
    {
        if (string.IsNullOrEmpty(folderName)) return "";
        var match = IndexPrefixRegex.Match(folderName);
        return match.Success ? match.Groups[1].Value : "";
    }

    public static string StripIndex(string folderName)
    {
        if (string.IsNullOrEmpty(folderName)) return folderName;
        var match = IndexPrefixRegex.Match(folderName);
        return match.Success ? folderName[match.Length..] : folderName;
    }
}

/* ==================== 应用设置 ==================== */

public sealed class AppSettings
{
    public string WorkspaceRoot { get; set; } = "";
    public string LastProjectPath { get; set; } = "";
}

public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string ExeConfig =
        Path.Combine(AppContext.BaseDirectory, "settings.json");

    private static readonly string LocalConfig = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "案卷", "settings.json");

    public static string DefaultWorkspaceRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "工作文档");

    public static AppSettings Load()
    {
        foreach (var path in new[] { ExeConfig, LocalConfig })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
                if (settings == null) continue;
                settings.WorkspaceRoot = string.IsNullOrWhiteSpace(settings.WorkspaceRoot)
                    ? DefaultWorkspaceRoot
                    : settings.WorkspaceRoot;
                settings.LastProjectPath ??= "";
                return settings;
            }
            catch (Exception ex)
            {
                // 配置损坏时记录原因，并尝试下一个位置
                AppLog.Warn($"读取设置失败：{path}", ex);
            }
        }

        return new AppSettings { WorkspaceRoot = DefaultWorkspaceRoot };
    }

    public static void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        foreach (var path in new[] { ExeConfig, LocalConfig })
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, json);
                return;
            }
            catch (Exception ex)
            {
                // 尝试下一个位置
                AppLog.Warn($"保存设置失败：{path}", ex);
            }
        }
    }
}

/* ==================== .archive.json ==================== */

public sealed class ProjectArchive
{
    public const string FileName = ".archive.json";

    /// <summary>当前程序能识别的最高归档版本；更高版本不会被当作普通文件夹递归。</summary>
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string Kind { get; set; } = "project";
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public List<NodeArchive> Nodes { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool Exists(string projectDirectory)
        => File.Exists(Path.Combine(projectDirectory, FileName));

    /// <summary>读取并校验归档文件；失败时返回 false 并通过 error 说明原因。</summary>
    public static bool TryRead(string projectDirectory, out ProjectArchive? archive, out string error)
    {
        archive = null;
        error = "";
        var path = Path.Combine(projectDirectory, FileName);
        try
        {
            if (!File.Exists(path))
            {
                error = "未找到 .archive.json";
                return false;
            }

            var result = JsonSerializer.Deserialize<ProjectArchive>(File.ReadAllText(path), JsonOptions);
            if (result == null)
            {
                error = "归档文件内容为空或格式错误";
                return false;
            }

            if (result.Version < 1)
            {
                error = $"归档版本无效：{result.Version}";
                return false;
            }

            if (result.Version > CurrentVersion)
            {
                error = $"归档由更高版本写入（{result.Version} > {CurrentVersion}）";
                return false;
            }

            if (!string.IsNullOrEmpty(result.Kind) && result.Kind != "project")
            {
                error = $"归档类型不是项目：{result.Kind}";
                return false;
            }

            result.Nodes ??= new List<NodeArchive>();
            archive = result;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error($"读取项目归档失败：{path}", ex);
            return false;
        }
    }

    public static ProjectArchive? Read(string projectDirectory)
        => TryRead(projectDirectory, out var archive, out _) ? archive : null;

    public void Write(string projectDirectory)
    {
        Version = CurrentVersion;
        Kind = string.IsNullOrWhiteSpace(Kind) ? "project" : Kind;
        var path = Path.Combine(projectDirectory, FileName);
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, path, true);
        }
        catch (Exception ex)
        {
            AppLog.Error($"写入项目归档失败：{path}", ex);
            throw;
        }
    }
}

public sealed class NodeArchive
{
    public string Id { get; set; } = "";
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string Date { get; set; } = "";
    public string Status { get; set; } = "";
    public string Note { get; set; } = "";
    public string Folder { get; set; } = "";
}

/* ==================== 磁盘扫描 ==================== */

public static class DiskScan
{
    /// <summary>附件扫描的统一递归深度；树、统计、展平与复制共用，避免三者结果不一致。</summary>
    public const int MaxDepth = 32;

    /// <summary>一次遍历节点目录，同时产出附件树、文件统计与内存文件索引。</summary>
    public static NodeScanResult ScanNode(string directory, NodeItem owner)
    {
        var result = new NodeScanResult();
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return result;

        ScanDirectory(directory, owner, null, "", 0, result);
        return result;
    }

    private static void ScanDirectory(string directory, NodeItem owner, AttachmentItem? parent,
        string prefix, int depth, NodeScanResult result)
    {
        if (depth > MaxDepth)
        {
            AppLog.Warn($"附件扫描超过最大深度 {MaxDepth}，已跳过：{directory}");
            return;
        }

        var entries = new List<AttachmentItem>();

        try
        {
            // 先枚举文件，保证「全部附件」中的顺序与目录层级一致
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                try
                {
                    if (IsHiddenOrSystem(file)) continue;
                    var info = new FileInfo(file);
                    var ext = info.Extension.TrimStart('.').ToUpperInvariant();
                    var item = new AttachmentItem
                    {
                        Name = info.Name,
                        FullPath = file,
                        Size = info.Length,
                        AddedAt = info.LastWriteTime,
                        Owner = owner,
                        Parent = parent
                    };
                    entries.Add(item);
                    result.FileCount++;
                    result.TotalSize += info.Length;
                    result.Files.Add(new AttachmentView
                    {
                        Name = info.Name,
                        FullPath = file,
                        Ext = item.Ext,
                        Size = info.Length,
                        SubText = $"{prefix}{ext} · {Formats.Size(info.Length)}",
                        IconText = item.IconText,
                        IconKind = item.IconKind
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"跳过无法读取的文件：{file}", ex);
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                try
                {
                    if (IsHiddenOrSystem(sub)) continue;
                    var folder = new AttachmentItem
                    {
                        Name = Path.GetFileName(sub),
                        FullPath = sub,
                        IsDirectory = true,
                        AddedAt = Directory.GetLastWriteTime(sub),
                        Owner = owner,
                        Parent = parent
                    };
                    ScanDirectory(sub, owner, folder, prefix + Path.GetFileName(sub) + " / ", depth + 1, result);
                    entries.Add(folder);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"跳过无法访问的目录：{sub}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"无法枚举目录：{directory}", ex);
        }

        // 文件夹在前，再按名称排序（与原有展示一致）
        entries.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        if (parent != null)
        {
            foreach (var entry in entries) parent.Children.Add(entry);
        }
        else
        {
            foreach (var entry in entries) result.Entries.Add(entry);
        }
    }

    public static bool IsHiddenOrSystem(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取文件属性失败：{path}", ex);
            return false;
        }
    }
}

/// <summary>单次磁盘遍历的产物：附件树 + 文件统计 + 内存文件索引。</summary>
public sealed class NodeScanResult
{
    public List<AttachmentItem> Entries { get; } = new();
    public List<AttachmentView> Files { get; } = new();
    public int FileCount { get; set; }
    public long TotalSize { get; set; }
}

/* ==================== 回收站 ==================== */

public static class RecycleBin
{
    private const uint FOF_SILENT = 0x0004;
    private const uint FOF_NOCONFIRMATION = 0x0010;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOERRORUI = 0x0400;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;

    private static readonly Guid ShellItemIid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    /* ---------- IFileOperation（替代已过时的 SHFileOperation，支持长路径） ---------- */

    [ComImport]
    [Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperationCom
    {
    }

    [ComImport]
    [Guid("947aab5a-5c1e-4b6f-9d5a-2b6c7f3e1a00")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IntPtr pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string? pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IntPtr psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IntPtr psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IntPtr psiItem, IntPtr psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IntPtr psiDestinationFolder);
        [PreserveSig] int CopyItem(IntPtr psiItem, IntPtr psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IntPtr psiDestinationFolder);
        [PreserveSig] int DeleteItem(IntPtr psiItem, IntPtr pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(IntPtr psiDestinationFolder, uint dwFileAttributes,
            [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false, ExactSpelling = true)]
    private static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        [In] ref Guid riid,
        out IntPtr ppv);

    private static void ThrowIfFailed(int hr, string step)
    {
        if (hr < 0)
        {
            var exception = Marshal.GetExceptionForHR(hr)
                            ?? new COMException($"{step} 失败 (0x{hr:X8})", hr);
            throw exception;
        }
    }

    /// <summary>把文件或目录移到回收站；失败时通过 error 返回具体原因。</summary>
    public static bool Delete(string path, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "路径为空";
            return false;
        }

        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error($"检查待删除路径失败：{path}", ex);
            return false;
        }

        object? operationObject = null;
        var shellItem = IntPtr.Zero;
        try
        {
            operationObject = new FileOperationCom();
            var operation = (IFileOperation)operationObject;

            ThrowIfFailed(operation.SetOperationFlags(
                FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOFX_RECYCLEONDELETE),
                "SetOperationFlags");

            var iid = ShellItemIid;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out shellItem);
            ThrowIfFailed(operation.DeleteItem(shellItem, IntPtr.Zero), "DeleteItem");
            ThrowIfFailed(operation.PerformOperations(), "PerformOperations");

            operation.GetAnyOperationsAborted(out var aborted);
            if (aborted)
            {
                error = "操作被取消或未能完成";
                AppLog.Warn($"移动到回收站未完成：{path}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error($"移动到回收站失败：{path}", ex);
            return false;
        }
        finally
        {
            if (shellItem != IntPtr.Zero)
            {
                try { Marshal.Release(shellItem); }
                catch (Exception ex) { AppLog.Warn("释放 ShellItem 失败", ex); }
            }

            if (operationObject != null)
            {
                try { Marshal.FinalReleaseComObject(operationObject); }
                catch (Exception ex) { AppLog.Warn("释放 IFileOperation 失败", ex); }
            }
        }
    }
}

/* ==================== 工作区存储 ==================== */

public sealed class WorkspaceStore
{
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    public string RootPath { get; }

    private WorkspaceStore(string root)
    {
        RootPath = Path.GetFullPath(root);
    }

    /// <summary>校验并打开工作区根目录；网络盘断开或驱动器不存在时返回 false 而不是抛出异常。</summary>
    public static bool TryCreate(string root, out WorkspaceStore? store, out string error)
    {
        store = null;
        error = "";

        try
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                error = "工作区路径为空";
                return false;
            }

            var full = Path.GetFullPath(root.Trim().Trim('"'));

            if (!Directory.Exists(full))
            {
                // 区分「驱动器/网络盘不可用」与「目录尚未创建」
                var pathRoot = Path.GetPathRoot(full);
                if (!string.IsNullOrEmpty(pathRoot) && !Directory.Exists(pathRoot))
                {
                    error = $"无法访问驱动器或网络位置：{pathRoot}";
                    return false;
                }

                Directory.CreateDirectory(full);
            }

            if (!Directory.Exists(full))
            {
                error = "工作区目录无法创建";
                return false;
            }

            store = new WorkspaceStore(full);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error($"打开工作区失败：{root}", ex);
            return false;
        }
    }

    public List<WorkspaceItem> Load()
    {
        var roots = new List<WorkspaceItem>();
        foreach (var directory in SafeDirectories(RootPath))
        {
            var item = LoadItem(directory, null);
            if (item != null) roots.Add(item);
        }
        roots.Sort(CompareItems);
        return roots;
    }

    private WorkspaceItem? LoadItem(string directory, FolderNode? parent)
    {
        if (ProjectArchive.TryRead(directory, out var archive, out var error) && archive != null)
            return CreateProjectModel(directory, parent, archive);

        // 归档文件存在但损坏 / 版本过高时，绝不能把它当作普通文件夹递归，
        // 否则节点子目录会被误认成工作区文件夹。
        if (ProjectArchive.Exists(directory))
        {
            AppLog.Warn($"项目归档无效，按不可展开项目处理：{directory}；{error}");
            return CreateBrokenProjectModel(directory, parent);
        }

        var folder = new FolderNode
        {
            Name = Path.GetFileName(directory),
            FullPath = directory,
            Parent = parent
        };

        foreach (var sub in SafeDirectories(directory))
        {
            var child = LoadItem(sub, folder);
            if (child != null) folder.Children.Add(child);
        }
        SortChildren(folder);
        return folder;
    }

    private static Project CreateBrokenProjectModel(string directory, FolderNode? parent)
        => new()
        {
            Name = StripIndexPrefix(Path.GetFileName(directory)),
            FullPath = directory,
            Parent = parent,
            Code = "",
            CreatedAt = "",
            Description = "（.archive.json 已损坏或由更高版本写入，无法读取项目信息）"
        };

    private static Project CreateProjectModel(string directory, FolderNode? parent, ProjectArchive archive)
    {
        var folderName = Path.GetFileName(directory);
        var displayName = string.IsNullOrWhiteSpace(archive.Name)
            ? StripIndexPrefix(folderName)
            : archive.Name;

        var project = new Project
        {
            Name = displayName,
            FullPath = directory,
            Parent = parent,
            Code = archive.Code,
            CreatedAt = archive.CreatedAt,
            Description = archive.Description
        };

        foreach (var nodeArchive in archive.Nodes.OrderBy(n => n.Index))
        {
            if (string.IsNullOrWhiteSpace(nodeArchive.Name)) continue;
            var nodeFolder = string.IsNullOrWhiteSpace(nodeArchive.Folder)
                ? BuildNodeFolderName(nodeArchive.Index, nodeArchive.Name)
                : nodeArchive.Folder;

            var node = new NodeItem
            {
                Id = string.IsNullOrWhiteSpace(nodeArchive.Id) ? Guid.NewGuid().ToString("N") : nodeArchive.Id,
                Index = nodeArchive.Index,
                Name = nodeArchive.Name,
                Date = nodeArchive.Date,
                StatusText = nodeArchive.Status,
                Note = nodeArchive.Note,
                Folder = nodeFolder,
                FolderPath = Path.Combine(directory, nodeFolder)
            };
            // 附件的磁盘扫描统一放到后台进行，读取工作区时不再阻塞 UI。
            project.Nodes.Add(node);
        }

        return project;
    }

    public FolderNode CreateFolder(FolderNode? parent, string name)
    {
        var parentPath = parent?.FullPath ?? RootPath;
        Directory.CreateDirectory(parentPath);
        var directory = MakeUniquePath(parentPath, Sanitize(name));
        Directory.CreateDirectory(directory);

        return new FolderNode
        {
            Name = Path.GetFileName(directory),
            FullPath = directory,
            Parent = parent,
            IsExpanded = true
        };
    }

    public Project CreateProject(FolderNode? parent, string name, string description)
    {
        var parentPath = parent?.FullPath ?? RootPath;
        Directory.CreateDirectory(parentPath);
        var directory = MakeUniquePath(parentPath, $"{NextProjectIndex(parentPath):00}_" + Sanitize(name));
        Directory.CreateDirectory(directory);

        var archive = new ProjectArchive
        {
            Name = name,
            Code = NextProjectCode(parentPath),
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd"),
            Description = description
        };
        archive.Write(directory);

        return new Project
        {
            Name = name,
            FullPath = directory,
            Parent = parent,
            Code = archive.Code,
            CreatedAt = archive.CreatedAt,
            Description = description
        };
    }

    public string RenameFolder(FolderNode folder, string newName)
    {
        var parentPath = folder.Parent?.FullPath ?? RootPath;
        var target = MakeUniquePath(parentPath, Sanitize(newName), folder.FullPath);
        if (!string.Equals(target, folder.FullPath, StringComparison.OrdinalIgnoreCase))
            Directory.Move(folder.FullPath, target);
        return target;
    }

    public string RenameProject(Project project, string newName)
    {
        var parentPath = project.Parent?.FullPath ?? RootPath;
        var prefix = ParseIndexPrefix(Path.GetFileName(project.FullPath.TrimEnd(Path.DirectorySeparatorChar))) is int n
            ? $"{n:00}_"
            : "";
        var target = MakeUniquePath(parentPath, prefix + Sanitize(newName), project.FullPath);
        if (!string.Equals(target, project.FullPath, StringComparison.OrdinalIgnoreCase))
            Directory.Move(project.FullPath, target);

        var archive = BuildArchive(project, newName);
        archive.Write(target);
        return target;
    }

    public NodeItem CreateNode(Project project, string name, string date, string status, string note)
    {
        var index = project.Nodes.Count == 0 ? 1 : project.Nodes.Max(n => n.Index) + 1;
        var folderName = MakeUniquePath(project.FullPath, BuildNodeFolderName(index, name));
        var directory = Path.Combine(project.FullPath, folderName);
        Directory.CreateDirectory(directory);

        var node = new NodeItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Index = index,
            Name = name,
            Date = date,
            StatusText = status,
            Note = note,
            Folder = folderName,
            FolderPath = directory
        };
        node.RefreshFromDisk();
        project.Nodes.Add(node);
        SaveProject(project);
        return node;
    }

    /// <summary>在节点当前上传目录下新建文件夹，返回新文件夹路径。</summary>
    public string CreateNodeFolder(NodeItem node, string name)
    {
        var parent = node.CurrentFolderPath;
        Directory.CreateDirectory(parent);
        var target = MakeUniquePath(parent, name);
        Directory.CreateDirectory(target);
        node.RefreshFromDisk();
        return target;
    }

    public string RenameNode(Project project, NodeItem node, string newName)
    {
        var target = MakeUniquePath(project.FullPath, BuildNodeFolderName(node.Index, newName), node.FolderPath);
        if (!string.Equals(target, node.FolderPath, StringComparison.OrdinalIgnoreCase) && Directory.Exists(node.FolderPath))
            Directory.Move(node.FolderPath, target);

        node.Name = newName;
        node.FolderPath = target;
        node.Folder = Path.GetFileName(target);
        node.RefreshFromDisk();

        var archive = BuildArchive(project);
        var entry = archive.Nodes.FirstOrDefault(n => n.Id == node.Id);
        if (entry != null)
        {
            entry.Name = newName;
            entry.Folder = Path.GetFileName(target);
        }
        archive.Write(project.FullPath);
        return target;
    }

    public bool DeleteNode(Project project, NodeItem node, out string error)
    {
        if (!RecycleBin.Delete(node.FolderPath, out error))
            return false;

        var archive = BuildArchive(project);
        archive.Nodes.RemoveAll(n => n.Id == node.Id);
        archive.Write(project.FullPath);
        return true;
    }

    public void SaveProject(Project project)
        => BuildArchive(project).Write(project.FullPath);

    /// <summary>修改节点信息；名称变化时同步重命名节点文件夹并写入 .archive.json。</summary>
    public void UpdateNode(Project project, NodeItem node, string name, string date, string status, string note)
    {
        if (!string.Equals(node.Name, name, StringComparison.Ordinal))
            RenameNode(project, node, name);

        node.Date = date;
        node.StatusText = status;
        node.Note = note;
        SaveProject(project);
    }

    /// <summary>修改项目信息；名称变化时同步重命名项目文件夹。返回最新项目路径。</summary>
    public string UpdateProject(Project project, string name, string code, string description, string createdAt)
    {
        project.Code = code;
        project.Description = description;
        project.CreatedAt = createdAt;

        var target = project.FullPath;
        if (!string.Equals(project.Name, name, StringComparison.Ordinal))
        {
            target = RenameProject(project, name);
            project.Name = name;
            project.FullPath = target;
        }

        SaveProject(project);
        return target;
    }

    public (int Files, int Folders) CopyInto(NodeItem node, IEnumerable<string> sources)
    {
        var targetDirectory = node.CurrentFolderPath;
        Directory.CreateDirectory(node.FolderPath);
        Directory.CreateDirectory(targetDirectory);

        var files = 0;
        var folders = 0;

        foreach (var source in sources)
        {
            try
            {
                if (File.Exists(source))
                {
                    if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(targetDirectory),
                            StringComparison.OrdinalIgnoreCase)) continue;
                    var destination = MakeUniqueFilePath(targetDirectory, Path.GetFileName(source));
                    File.Copy(source, destination, false);
                    files++;
                }
                else if (Directory.Exists(source))
                {
                    var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar));
                    var destination = MakeUniqueFilePath(targetDirectory, string.IsNullOrEmpty(name) ? "目录" : name);
                    files += CopyDirectory(source, destination, 0);
                    folders++;
                }
            }
            catch (Exception ex)
            {
                // 单个文件/目录复制失败时继续处理其余项目，同时记录原因
                AppLog.Warn($"复制失败：{source}", ex);
            }
        }

        node.RefreshFromDisk();
        return (files, folders);
    }

    public string RenameAttachment(AttachmentItem item, string newName)
    {
        var parent = Path.GetDirectoryName(item.FullPath);
        if (parent == null) return item.FullPath;

        var target = MakeUniquePath(parent, newName, item.FullPath);
        if (string.Equals(target, item.FullPath, StringComparison.OrdinalIgnoreCase)) return target;
        if (item.IsDirectory) Directory.Move(item.FullPath, target);
        else File.Move(item.FullPath, target);

        item.Name = Path.GetFileName(target);
        item.FullPath = target;
        return target;
    }

    public bool DeleteAttachment(AttachmentItem item, out string error)
    {
        item.Owner?.LeaveFolderOfPath(item.FullPath);
        var deleted = RecycleBin.Delete(item.FullPath, out error);
        if (deleted) item.Owner?.RefreshFromDisk();
        return deleted;
    }

    /// <summary>把文件夹或项目移动到目标文件夹（null 表示工作区根目录），返回移动后的路径。</summary>
    public string MoveWorkspaceItem(WorkspaceItem item, FolderNode? target)
    {
        var targetParent = target?.FullPath ?? RootPath;
        Directory.CreateDirectory(targetParent);

        var folderName = Path.GetFileName(item.FullPath.TrimEnd(Path.DirectorySeparatorChar));
        var targetPath = MakeUniquePath(targetParent, folderName, item.FullPath);
        if (string.Equals(targetPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
            return targetPath;

        Directory.Move(item.FullPath, targetPath);
        return targetPath;
    }

    /// <summary>把附件树中的文件/目录移动到目标目录，返回移动后的路径。</summary>
    public string MoveAttachment(AttachmentItem item, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        var name = Path.GetFileName(item.FullPath.TrimEnd(Path.DirectorySeparatorChar));
        var target = MakeUniquePath(targetDirectory, name, item.FullPath);
        if (string.Equals(target, item.FullPath, StringComparison.OrdinalIgnoreCase))
            return target;

        if (item.IsDirectory) Directory.Move(item.FullPath, target);
        else File.Move(item.FullPath, target);
        return target;
    }

    public bool DeleteWorkspaceItem(string path, out string error)
        => RecycleBin.Delete(path, out error);

    /* ---------------- 内部辅助 ---------------- */

    private static ProjectArchive BuildArchive(Project project, string? nameOverride = null)
        => new()
        {
            Name = nameOverride ?? project.Name,
            Code = project.Code,
            Description = project.Description,
            CreatedAt = project.CreatedAt,
            Nodes = project.Nodes
                .OrderBy(n => n.Index)
                .Select(n => new NodeArchive
                {
                    Id = n.Id,
                    Index = n.Index,
                    Name = n.Name,
                    Date = n.Date,
                    Status = n.StatusText,
                    Note = n.Note,
                    Folder = n.Folder
                })
                .ToList()
        };

    /// <summary>递归复制目录，返回成功复制的文件数；深度上限与附件扫描保持一致。</summary>
    private static int CopyDirectory(string source, string destination, int depth)
    {
        if (depth > DiskScan.MaxDepth)
        {
            AppLog.Warn($"复制目录超过最大深度 {DiskScan.MaxDepth}，已跳过：{source}");
            return 0;
        }

        Directory.CreateDirectory(destination);
        var count = 0;

        foreach (var file in Directory.EnumerateFiles(source))
        {
            try
            {
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), false);
                count++;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"复制文件失败：{file}", ex);
            }
        }

        foreach (var sub in Directory.EnumerateDirectories(source))
        {
            try
            {
                if (DiskScan.IsHiddenOrSystem(sub)) continue;
                count += CopyDirectory(sub, Path.Combine(destination, Path.GetFileName(sub)), depth + 1);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"复制目录失败：{sub}", ex);
            }
        }

        return count;
    }

    private static IEnumerable<string> SafeDirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory)
                .Where(path => !DiskScan.IsHiddenOrSystem(path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"无法枚举目录：{directory}", ex);
            return Array.Empty<string>();
        }
    }

    private static void SortChildren(FolderNode folder)
    {
        var ordered = folder.Children.ToList();
        ordered.Sort(CompareItems);
        folder.Children.Clear();
        foreach (var item in ordered) folder.Children.Add(item);
    }

    /// <summary>文件夹在前；项目按磁盘文件夹的序号排序（支持多位序号），没有序号时排在最后，再按名称排序。</summary>
    private static int CompareItems(WorkspaceItem a, WorkspaceItem b)
    {
        var aIsProject = a is Project;
        if (aIsProject != b is Project) return aIsProject ? 1 : -1;

        if (aIsProject)
        {
            var byIndex = ProjectIndex(a).CompareTo(ProjectIndex(b));
            if (byIndex != 0) return byIndex;
        }

        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static int ProjectIndex(WorkspaceItem item)
        => item is Project project
            ? ParseIndexPrefix(project.FolderName) ?? int.MaxValue
            : int.MaxValue;

    public static string BuildNodeFolderName(int index, string name)
        => $"{index:00}_{Sanitize(name)}";

    private static string StripIndexPrefix(string folderName)
        => WorkspaceNaming.StripIndex(folderName);

    /// <summary>解析「序号_名称」形式的序号前缀，支持一位及多位序号；无法识别时返回 null。</summary>
    private static int? ParseIndexPrefix(string folderName)
        => WorkspaceNaming.ParseIndex(folderName);

    /// <summary>计算父目录下下一个可用的项目序号（取现有项目序号最大值 + 1）。</summary>
    private int NextProjectIndex(string parentPath)
    {
        var max = 0;
        foreach (var directory in SafeDirectories(parentPath))
        {
            if (ProjectArchive.Read(directory) == null) continue;
            var index = ParseIndexPrefix(Path.GetFileName(directory));
            if (index.HasValue && index.Value > max) max = index.Value;
        }
        return max + 1;
    }

    /// <summary>生成不会与同目录现有项目重复的编号，例如 PRJ-2026-003。</summary>
    private string NextProjectCode(string parentPath)
    {
        var year = DateTime.Now.Year;
        var prefix = $"PRJ-{year}-";
        var max = 0;

        foreach (var directory in SafeDirectories(parentPath))
        {
            var archive = ProjectArchive.Read(directory);
            if (archive == null || string.IsNullOrWhiteSpace(archive.Code)) continue;
            if (!archive.Code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (int.TryParse(archive.Code[prefix.Length..], out var sequence) && sequence > max)
                max = sequence;
        }

        return $"{prefix}{max + 1:000}";
    }

    private static string Sanitize(string name)
    {
        var cleaned = new string(name.Select(c => InvalidChars.Contains(c) ? '_' : c).ToArray())
            .Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "未命名" : cleaned;
    }

    private static string MakeUniquePath(string parent, string desiredName, string? currentPath = null)
    {
        var name = Sanitize(desiredName);
        var candidate = Path.Combine(parent, name);
        if (currentPath != null && string.Equals(candidate, currentPath, StringComparison.OrdinalIgnoreCase))
            return candidate;

        var index = 2;
        while (Directory.Exists(candidate) || File.Exists(candidate))
        {
            var suffixed = $"{name} ({index++})";
            candidate = Path.Combine(parent, suffixed);
        }
        return candidate;
    }

    private static string MakeUniqueFilePath(string directory, string fileName)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var index = 2;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = Path.Combine(directory, $"{baseName} ({index++}){extension}");
        return candidate;
    }
}
