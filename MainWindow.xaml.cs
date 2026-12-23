using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace ProjectNodeManager;

public sealed partial class MainWindow : Window
{
    private const string WorkspaceDragFormat = "PNM.WorkspaceItem";
    private const string AttachmentDragFormat = "PNM.AttachmentItem";
    private const int DefaultWidth = 1420;
    private const int DefaultHeight = 780;
    private const int MinWidth = 1180;
    private const int MinHeight = 700;

    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(2400) };
    private Func<string, string?>? _renameHandler;
    private string _renameOriginal = "";
    private bool _windowSizingHooked;

    public MainViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();

        Title = "案卷 · 项目节点文件管理";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ApplyBackdrop();
        ResizeWindow();
        Activated += OnFirstActivated;

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastHost.Opacity = 0;
        };

        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.NodeCount) or nameof(MainViewModel.FileCount))
                RefreshTabTexts();
            if (e.PropertyName is nameof(MainViewModel.TabIndex))
                SelectTabItem(ViewModel.TabIndex);
        };

        RefreshTabTexts();
        SelectTabItem(ViewModel.TabIndex);
        RootGrid.Loaded += (_, _) => _ = ShowStartupWarningAsync();
    }

    private void ApplyBackdrop()
    {
        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop();
        else if (DesktopAcrylicController.IsSupported())
            SystemBackdrop = new DesktopAcrylicBackdrop();
        else if (Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out var brush)
                 && brush is Brush solid)
            RootGrid.Background = solid;
    }

    private void ResizeWindow()
    {
        try
        {
            var appWindow = AppWindow;

            // AppWindow 里的一切都是物理像素；DefaultWidth/Height 是逻辑像素，
            // 必须按所在显示器的缩放换算，否则 125% 下界面只剩 1136x624 DIP。
            var scale = GetScaleFactor();
            var width = (int)Math.Round(DefaultWidth * scale);
            var height = (int)Math.Round(DefaultHeight * scale);
            appWindow.Resize(new SizeInt32(width, height));
            MoveToDisplayCenter(appWindow, width, height);

            if (_windowSizingHooked) return;
            _windowSizingHooked = true;
            appWindow.Changed += OnAppWindowChanged;
        }
        catch (Exception ex)
        {
            AppLog.Warn("设置窗口尺寸失败", ex);
        }
    }

    /// <summary>窗口显示前拿不到显示器真实 DPI，首次激活后再按实际缩放校正一次。</summary>
    private void OnFirstActivated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= OnFirstActivated;
        ResizeWindow();
    }

    private static void MoveToDisplayCenter(AppWindow appWindow, int width, int height)
    {
        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        if (area == null) return;

        var work = area.WorkArea;
        var x = work.X + Math.Max(0, (work.Width - width) / 2);
        var y = work.Y + Math.Max(0, (work.Height - height) / 2);
        appWindow.Move(new PointInt32(x, y));
    }

    /// <summary>
    /// 当前窗口所在显示器的缩放比例（96 DPI 为 1.0）。
    /// 窗口显示前 GetDpiForWindow 只会返回系统 DPI，所以优先按监视器查询。
    /// </summary>
    private double GetScaleFactor()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero
                && GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0
                && dpiX > 0)
            {
                return dpiX / 96.0;
            }

            var dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取窗口 DPI 失败", ex);
            return 1.0;
        }
    }

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>WinUI 3 的 AppWindow 没有最小尺寸属性，这里手动约束，避免布局被压坏。</summary>
    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange) return;

        var size = sender.Size;
        var scale = GetScaleFactor();
        var width = Math.Max(size.Width, (int)Math.Round(MinWidth * scale));
        var height = Math.Max(size.Height, (int)Math.Round(MinHeight * scale));
        if (width == size.Width && height == size.Height) return;

        sender.Resize(new SizeInt32(width, height));
    }

    private async Task ShowStartupWarningAsync()
    {
        if (string.IsNullOrWhiteSpace(ViewModel.StartupWarning)) return;
        try
        {
            await new ContentDialog
            {
                Title = "工作区无法打开",
                Content = ViewModel.StartupWarning,
                CloseButtonText = "知道了",
                XamlRoot = RootGrid.XamlRoot
            }.ShowAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("显示启动提示失败", ex);
        }
    }

    /* ==================== 标签页 ==================== */

    private void RefreshTabTexts()
    {
        TabNodes.Text = $"节点流转  {ViewModel.NodeCount}";
        TabFiles.Text = $"全部附件  {ViewModel.FileCount}";
    }

    private void SelectTabItem(int index)
    {
        var item = index switch
        {
            1 => TabFiles,
            2 => TabInfo,
            _ => TabNodes
        };
        if (!ReferenceEquals(Tabs.SelectedItem, item)) Tabs.SelectedItem = item;
    }

    private void OnTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var index = ReferenceEquals(sender.SelectedItem, TabFiles) ? 1
            : ReferenceEquals(sender.SelectedItem, TabInfo) ? 2 : 0;
        ViewModel.SetTab(index);
    }

    /* ==================== 目录树 ==================== */

    private void OnTreeItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not TreeRow row) return;

        if (row.Project is { } project)
        {
            ViewModel.SelectProject(project);
            // 点击搜索结果后结束搜索，恢复完整目录树
            if (ViewModel.IsProjectSearching)
            {
                ProjectSearchBox.Text = "";
                ViewModel.SetProjectSearch("");
            }
            return;
        }

        ViewModel.ToggleExpanded(row);
    }

    private void OnTreeRowRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeRow row } anchor) return;
        e.Handled = true;

        var menu = new MenuFlyout();

        if (row.Project is { } project)
        {
            menu.Items.Add(MenuItem("打开项目", () => ViewModel.SelectProject(project)));
            menu.Items.Add(MenuItem("在资源管理器中打开", () => SafeOpenFolder(project.FullPath)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("重命名项目…", () => BeginRename("重命名项目", project.FullPath, project.Name,
                name => ViewModel.RenameProject(project, name))));
            menu.Items.Add(MenuItem("删除项目（移到回收站）", async () => await ConfirmDeleteProjectAsync(project)));
        }
        else if (row.Folder is { } folder)
        {
            menu.Items.Add(MenuItem("新建文件夹", () => OpenFolderDialog(folder)));
            menu.Items.Add(MenuItem("新建项目", () => OpenProjectDialog(folder)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("在资源管理器中打开", () => SafeOpenFolder(folder.FullPath)));
            menu.Items.Add(MenuItem("重命名文件夹…", () => BeginRename("重命名文件夹", folder.DisplayPath, folder.Name,
                name => ViewModel.RenameFolder(folder, name))));
            menu.Items.Add(MenuItem("删除文件夹（移到回收站）", async () => await ConfirmDeleteFolderAsync(folder)));
        }
        else
        {
            return;
        }

        menu.ShowAt(anchor, new FlyoutShowOptions { Position = e.GetPosition(anchor) });
    }

    private void OnTreeAddClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeRow { Folder: { } folder } } anchor) return;

        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("新建文件夹", () => OpenFolderDialog(folder)));
        menu.Items.Add(MenuItem("新建项目", () => OpenProjectDialog(folder)));
        menu.ShowAt(anchor);
    }

    private void OnCreateProjectClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor) return;
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("新建项目", () => OpenProjectDialog(null)));
        menu.Items.Add(MenuItem("新建文件夹", () => OpenFolderDialog(null)));
        menu.ShowAt(anchor);
    }

    private static MenuFlyoutItem MenuItem(string text, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        return item;
    }

    /* ---------- 目录树拖拽：移动文件夹 / 项目 ---------- */

    private void OnTreeDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not TreeRow { Item: { } item })
        {
            e.Cancel = true;
            return;
        }

        e.Data.Properties[WorkspaceDragFormat] = item;
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private static WorkspaceItem? GetWorkspaceDragItem(DragEventArgs e)
        => e.DataView.Properties.TryGetValue(WorkspaceDragFormat, out var value) ? value as WorkspaceItem : null;

    private void OnTreeRowDragOver(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.DataContext as TreeRow;
        var item = GetWorkspaceDragItem(e);

        e.AcceptedOperation = item != null && target?.Folder != null &&
                              ViewModel.CanMoveWorkspaceItem(item, target.Folder)
            ? DataPackageOperation.Move
            : DataPackageOperation.None;
        e.Handled = true;
    }

    private void OnTreeRowDrop(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.DataContext as TreeRow;
        var item = GetWorkspaceDragItem(e);
        if (item == null || target?.Folder == null) return;

        e.Handled = true;
        var error = ViewModel.MoveWorkspaceItem(item, target.Folder);
        ShowToast(error == null ? $"已移动到「{target.Folder.Name}」" : $"移动失败：{error}");
    }

    /// <summary>拖到目录树空白处：移动到工作区根目录。</summary>
    private void OnTreeRootDragOver(object sender, DragEventArgs e)
    {
        var item = GetWorkspaceDragItem(e);
        e.AcceptedOperation = item != null && ViewModel.CanMoveWorkspaceItem(item, null)
            ? DataPackageOperation.Move
            : DataPackageOperation.None;
        e.Handled = true;
    }

    private void OnTreeRootDrop(object sender, DragEventArgs e)
    {
        var item = GetWorkspaceDragItem(e);
        if (item == null) return;

        e.Handled = true;
        var error = ViewModel.MoveWorkspaceItem(item, null);
        ShowToast(error == null ? "已移动到工作区根目录" : $"移动失败：{error}");
    }

    /* ==================== 搜索 ==================== */

    private void OnProjectSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        ViewModel.SetProjectSearch(sender.Text);
    }

    private void OnProjectSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var project = ViewModel.FirstProjectSearchResult;
        if (project == null)
        {
            ShowToast("没有匹配的项目");
            return;
        }

        ViewModel.SelectProject(project);
        sender.Text = "";
        ViewModel.SetProjectSearch("");
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => ViewModel.SetSearch(sender.Text);

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        if (sender.Text.Length == 0) ViewModel.SetSearch("");
    }

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        ViewModel.SetSearch("");
    }

    /// <summary>Esc 依次清除项目搜索、全局筛选；弹窗内的 Esc 由 ContentDialog 自己处理。</summary>
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape) return;

        if (ProjectSearchBox.Text.Length > 0 || ViewModel.IsProjectSearching)
        {
            ProjectSearchBox.Text = "";
            ViewModel.SetProjectSearch("");
            e.Handled = true;
        }
        else if (SearchBox.Text.Length > 0 || ViewModel.HasFilter)
        {
            SearchBox.Text = "";
            ViewModel.SetSearch("");
            e.Handled = true;
        }
    }

    /* ==================== 项目操作 ==================== */

    private void OpenProjectDialog(FolderNode? parent) => _ = CreateProjectAsync(parent);

    private async Task CreateProjectAsync(FolderNode? parent)
    {
        var panel = NewFormPanel();
        panel.Children.Add(HintText("项目会以独立文件夹归档到当前工作区，并自动生成 .archive.json。"));
        var nameBox = AddField(panel, "项目名称");
        var descBox = AddField(panel, "项目描述", "", multiline: true);

        var dialog = BuildDialog("新建项目", panel, "创建项目");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var name = nameBox.Text.Trim();
        if (name.Length == 0) return;

        var project = ViewModel.AddProject(parent, name, descBox.Text.Trim());
        ViewModel.SelectProject(project);
        ShowToast($"已创建项目「{project.Name}」：{project.DocRoot}");
    }

    private void OnEmptyCreateProjectClick(object sender, RoutedEventArgs e) => OpenProjectDialog(null);

    private void OnEditProjectClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentProject == null)
        {
            ShowToast("请先在左侧选择一个项目");
            return;
        }
        _ = EditProjectAsync();
    }

    private async Task EditProjectAsync()
    {
        var project = ViewModel.CurrentProject;
        if (project == null) return;

        var panel = NewFormPanel();
        var nameBox = AddField(panel, "项目名称", project.Name);
        var codeBox = AddField(panel, "项目编号", project.Code);
        var createdBox = AddField(panel, "创建日期", project.CreatedAt);
        var descBox = AddField(panel, "项目说明", project.Description, multiline: true);

        var dialog = BuildDialog("编辑项目", panel, "保存");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var error = ViewModel.UpdateProject(nameBox.Text.Trim(), codeBox.Text, descBox.Text, createdBox.Text);
        ShowToast(error == null ? "项目信息已更新" : $"保存失败：{error}");
    }

    private void OnOpenProjectFolderClick(object sender, RoutedEventArgs e)
        => SafeOpenFolder(ViewModel.CurrentProject?.DocRoot);

    private void OnOpenWorkspaceFolderClick(object sender, RoutedEventArgs e)
        => SafeOpenFolder(ViewModel.WorkspaceRoot);

    private void OnCopyProjectPathClick(object sender, RoutedEventArgs e)
    {
        var path = ViewModel.CurrentProject?.DocRoot ?? ViewModel.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(path)) return;
        CopyText(path, path);
    }

    /* ==================== 节点操作 ==================== */

    private void OnNodeItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NodeItem node) ViewModel.SelectNode(node);
    }

    private void OnAddNodeClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentProject == null)
        {
            ShowToast("请先在左侧选择一个项目");
            return;
        }
        _ = AddNodeAsync();
    }

    private async Task AddNodeAsync()
    {
        var panel = NewFormPanel();
        panel.Children.Add(HintText($"将在「{ViewModel.CurrentProject?.FolderName}」下创建新的节点文件夹。"));
        var nameBox = AddField(panel, "节点名称");
        var dateBox = AddField(panel, "节点日期", DateTime.Now.ToString("yyyy-MM-dd"));
        var statusBox = AddField(panel, "状态");
        var noteBox = AddField(panel, "备注", "", multiline: true);

        var dialog = BuildDialog("新建节点", panel, "创建节点");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var name = nameBox.Text.Trim();
        var project = ViewModel.CurrentProject;
        if (name.Length == 0 || project == null) return;

        var node = ViewModel.AddNode(project, name, dateBox.Text.Trim(), statusBox.Text.Trim(), noteBox.Text.Trim());
        ViewModel.SelectNode(node);
        SelectTabItem(0);
        ShowToast($"已创建节点「{name}」并建立文件夹");
    }

    private void OnEditNodeClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedNode == null)
        {
            ShowToast("请先在流转图中选择一个节点");
            return;
        }
        _ = EditNodeAsync();
    }

    private async Task EditNodeAsync()
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;

        var panel = NewFormPanel();
        var nameBox = AddField(panel, "节点名称", node.Name);
        var dateBox = AddField(panel, "节点日期", node.Date);
        var statusBox = AddField(panel, "状态", node.StatusText);
        panel.Children.Add(HintText("包含「完成 / 通过 / 签署」为绿色，含「进行 / 评审 / 联调」为蓝色，含「风险 / 延期」为黄色。"));
        var noteBox = AddField(panel, "备注", node.Note, multiline: true);

        var dialog = BuildDialog("编辑节点", panel, "保存");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var error = ViewModel.UpdateNode(node, nameBox.Text.Trim(), dateBox.Text, statusBox.Text, noteBox.Text);
        ShowToast(error == null ? "节点信息已更新" : $"保存失败：{error}");
    }

    private async void OnDeleteNodeClick(object sender, RoutedEventArgs e)
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;

        var confirmed = await ConfirmAsync("删除节点",
            $"将删除节点「{node.Name}」及其文件夹内的全部附件。\n文件会移到回收站，可从回收站恢复。");
        if (!confirmed) return;

        ShowToast(ViewModel.DeleteNode(node, out var error) ? $"节点「{node.Name}」已移到回收站" : $"删除失败：{error}");
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
        => SafeOpenFolder(ViewModel.SelectedNode?.FolderPath);

    /* ==================== 新建文件夹 / 重命名 ==================== */

    private void OpenFolderDialog(FolderNode? parent) => _ = CreateFolderAsync(parent);

    private async Task CreateFolderAsync(FolderNode? parent)
    {
        var panel = NewFormPanel();
        panel.Children.Add(HintText($"将在「{parent?.FullPath ?? ViewModel.WorkspaceRoot}」下新建文件夹"));
        var nameBox = AddField(panel, "文件夹名称");

        var dialog = BuildDialog("新建文件夹", panel, "创建");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var name = nameBox.Text.Trim();
        if (name.Length == 0) return;
        var folder = ViewModel.AddFolder(parent, name);
        ShowToast($"已创建文件夹「{folder.Name}」");
    }

    private void BeginRename(string title, string hint, string currentName, Func<string, string?> apply)
    {
        _renameHandler = apply;
        _renameOriginal = currentName;
        _ = RenameAsync(title, hint, currentName);
    }

    private async Task RenameAsync(string title, string hint, string currentName)
    {
        var panel = NewFormPanel();
        panel.Children.Add(HintText(hint));
        var nameBox = AddField(panel, "新名称", currentName);

        var dialog = BuildDialog(title, panel, "确定");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var name = nameBox.Text.Trim();
        if (name.Length == 0) return;
        if (string.Equals(name, _renameOriginal, StringComparison.Ordinal)) return;

        var error = _renameHandler?.Invoke(name);
        ShowToast(error == null ? "已重命名" : $"重命名失败：{error}");
    }

    /* ==================== 工作区设置 ==================== */

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => _ = ShowSettingsAsync();

    private void OnOpenSettingsTapped(object sender, TappedRoutedEventArgs e) => _ = ShowSettingsAsync();

    private async Task ShowSettingsAsync()
    {
        var panel = NewFormPanel();
        panel.Children.Add(HintText("切换后会重新扫描目录；原目录中的文件不会被移动或删除。"));
        var rootBox = AddField(panel, "工作区根目录", ViewModel.WorkspaceRoot);

        var browse = new Button { Content = "浏览…", HorizontalAlignment = HorizontalAlignment.Left };
        browse.Click += async (_, _) =>
        {
            var path = await PickFolderAsync();
            if (!string.IsNullOrEmpty(path)) rootBox.Text = path;
        };
        panel.Children.Add(browse);

        var errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Foreground = Res("SystemFillColorCriticalBrush")
        };
        panel.Children.Add(errorText);

        var dialog = BuildDialog("工作区设置", panel, "保存设置");
        var saved = false;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (ViewModel.SetWorkspaceRoot(rootBox.Text, out var error))
            {
                saved = true;
                return;
            }

            args.Cancel = true;
            errorText.Text = "✕ " + error;
            errorText.Visibility = Visibility.Visible;
        };

        await dialog.ShowAsync();
        if (!saved) return;

        SearchBox.Text = "";
        ViewModel.SetSearch("");
        SelectTabItem(0);
        ShowToast($"工作区已切换到 {ViewModel.WorkspaceRoot}");
    }

    /* ==================== 附件：上传 / 批量 / 文件夹 ==================== */

    private async void OnUploadClick(object sender, RoutedEventArgs e)
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;

        var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);

        var files = await picker.PickMultipleFilesAsync();
        if (files.Count == 0) return;

        var result = ViewModel.AddPaths(node, files.Select(file => file.Path));
        ShowToast(result.Files == 0
            ? "没有复制任何文件"
            : $"已复制 {result.Files} 个附件到「{node.AttachmentPathText}」");
    }

    private async void OnUploadFolderClick(object sender, RoutedEventArgs e)
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);

        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;

        var result = ViewModel.AddPaths(node, [folder.Path]);
        var name = Path.GetFileName(folder.Path.TrimEnd(Path.DirectorySeparatorChar));
        ShowToast(result.Folders == 0
            ? "没有复制任何目录"
            : $"已复制目录「{name}」，含 {result.Files} 个文件");
    }

    private void InitializePicker(object picker)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private void OnNodeDragOver(object sender, DragEventArgs e)
    {
        var hasFiles = e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = hasFiles ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (hasFiles && ViewModel.SelectedNode is { } node) node.IsDragOver = true;
        e.Handled = true;
    }

    private void OnNodeDragLeave(object sender, DragEventArgs e)
    {
        if (ViewModel.SelectedNode is { } node) node.IsDragOver = false;
    }

    private async void OnNodeDrop(object sender, DragEventArgs e)
    {
        var node = ViewModel.SelectedNode;
        if (node != null) node.IsDragOver = false;
        if (node == null) return;

        // 异步读取拖入项期间必须持有 deferral，否则 DataView 会失效。
        var deferral = e.GetDeferral();
        e.Handled = true;
        try
        {
            var paths = await GetStorageItemPathsAsync(e);
            if (paths.Count == 0) return;

            var result = ViewModel.AddPaths(node, paths);
            ShowToast(result.Files == 0 && result.Folders == 0
                ? "没有可复制的文件或目录"
                : $"已复制 {result.Files} 个文件" + (result.Folders > 0 ? $"，{result.Folders} 个目录（可点击进入）" : ""));
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static async Task<List<string>> GetStorageItemPathsAsync(DragEventArgs e)
    {
        var paths = new List<string>();
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return paths;

        var items = await e.DataView.GetStorageItemsAsync();
        foreach (var item in items)
        {
            if (!string.IsNullOrEmpty(item.Path)) paths.Add(item.Path);
        }
        return paths;
    }

    private void OnLeaveAttachmentFolderClick(object sender, RoutedEventArgs e)
        => ViewModel.SelectedNode?.LeaveFolder();

    private void OnSelectAllAttachments(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedNode is { } node) ViewModel.SetAllEntriesSelected(node, true);
    }

    private void OnClearAttachmentSelection(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedNode is { } node) ViewModel.SetAllEntriesSelected(node, false);
    }

    private async void OnDeleteSelectedAttachments(object sender, RoutedEventArgs e)
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;
        if (node.SelectedCount == 0)
        {
            ShowToast("请先勾选要删除的附件");
            return;
        }

        if (!await ConfirmAsync("批量删除附件",
                $"将把选中的 {node.SelectedCount} 项附件移到回收站，可从回收站恢复。")) return;

        var deleted = ViewModel.DeleteSelectedEntries(node, out var error);
        if (deleted == 0 && error.Length > 0) ShowToast($"删除失败：{error}");
        else if (deleted == 0) ShowToast("没有删除任何附件");
        else ShowToast($"已把 {deleted} 项附件移到回收站");
    }

    private void OnCreateAttachmentFolderClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedNode == null) return;
        _ = CreateAttachmentFolderAsync();
    }

    private async Task CreateAttachmentFolderAsync()
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;

        var panel = NewFormPanel();
        panel.Children.Add(HintText($"将在「{node.AttachmentPathText}」下新建文件夹"));
        var nameBox = AddField(panel, "文件夹名称");

        var dialog = BuildDialog("新建附件文件夹", panel, "创建");
        BindRequired(dialog, nameBox);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var path = ViewModel.CreateAttachmentFolder(node, nameBox.Text.Trim());
        if (path == null)
        {
            ShowToast("创建文件夹失败");
            return;
        }

        ShowToast($"已创建文件夹「{Path.GetFileName(path)}」，上传会保存到这里");
    }

    /* ==================== 附件树 ==================== */

    private void OnAttachmentRowTapped(object sender, TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AttachmentItem item) return;
        item.Owner?.SelectFolder(item);
    }

    private void OnAttachmentRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        switch ((sender as FrameworkElement)?.DataContext)
        {
            case AttachmentItem { IsBatchMode: true }:
                break;
            case AttachmentItem { IsDirectory: true } folder:
                folder.Owner?.EnterFolder(folder);
                break;
            case AttachmentItem file:
                OpenWithShell(file.FullPath);
                break;
        }
        e.Handled = true;
    }

    private void OnAttachmentRowRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AttachmentItem item } anchor) return;
        e.Handled = true;

        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem(item.IsDirectory ? "打开文件夹" : "打开文件", () =>
        {
            if (item.IsDirectory) item.Owner?.EnterFolder(item);
            else OpenWithShell(item.FullPath);
        }));

        if (item.IsDirectory && item.Owner is { } owner)
        {
            menu.Items.Add(MenuItem("上传文件到此", () =>
            {
                owner.SelectFolder(item);
                _ = ShowSelectedNodeUploadAsync();
            }));
            menu.Items.Add(MenuItem("在此新建文件夹…", () =>
            {
                owner.SelectFolder(item);
                _ = CreateAttachmentFolderAsync();
            }));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("重命名…", () =>
            BeginRename("重命名附件", item.SubText, item.Name, name => ViewModel.RenameAttachment(item, name))));
        menu.Items.Add(MenuItem("删除（移到回收站）", async () =>
        {
            if (!await ConfirmAsync("删除附件", $"确定把「{item.Name}」移到回收站吗？")) return;
            ShowToast(ViewModel.DeleteAttachment(item, out var error) ? "已移到回收站" : $"删除失败：{error}");
        }));

        menu.ShowAt(anchor, new FlyoutShowOptions { Position = e.GetPosition(anchor) });
    }

    private async Task ShowSelectedNodeUploadAsync()
    {
        var node = ViewModel.SelectedNode;
        if (node == null) return;

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);

        var files = await picker.PickMultipleFilesAsync();
        if (files.Count == 0) return;

        var result = ViewModel.AddPaths(node, files.Select(file => file.Path));
        ShowToast(result.Files == 0
            ? "没有复制任何文件"
            : $"已复制 {result.Files} 个附件到「{node.AttachmentPathText}」");
    }

    private void OnAttachmentDragItemsStarting(TreeView sender, TreeViewDragItemsStartingEventArgs args)
    {
        if (args.Items.FirstOrDefault() is not AttachmentItem item)
        {
            args.Cancel = true;
            return;
        }

        args.Data.Properties[AttachmentDragFormat] = item;
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private static AttachmentItem? GetAttachmentDragItem(DragEventArgs e)
        => e.DataView.Properties.TryGetValue(AttachmentDragFormat, out var value) ? value as AttachmentItem : null;

    private static bool CanMoveAttachmentTo(AttachmentItem item, AttachmentItem target)
    {
        if (!target.IsDirectory || item.Owner != target.Owner) return false;
        // 不能把文件夹拖进自己或自己的子目录
        for (var current = target; current != null; current = current.Parent)
            if (ReferenceEquals(current, item)) return false;
        return true;
    }

    private void OnAttachmentRowDragOver(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.DataContext as AttachmentItem;
        var dragged = GetAttachmentDragItem(e);
        if (dragged != null)
        {
            e.AcceptedOperation = target != null && CanMoveAttachmentTo(dragged, target)
                ? DataPackageOperation.Move
                : DataPackageOperation.None;
        }
        else
        {
            e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy
                : DataPackageOperation.None;
        }
        e.Handled = true;
    }

    private void OnAttachmentRowDragLeave(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AttachmentItem { Owner: { } owner })
            owner.IsDragOver = false;
    }

    private async void OnAttachmentRowDrop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AttachmentItem target) return;
        var node = target.Owner;
        var folder = target.IsDirectory ? target : target.Parent;
        if (node == null || folder == null) return;

        var deferral = e.GetDeferral();
        e.Handled = true;
        try
        {
            if (GetAttachmentDragItem(e) is { } dragged)
            {
                if (!CanMoveAttachmentTo(dragged, target)) return;

                var moveError = ViewModel.MoveAttachmentItem(dragged, target);
                ShowToast(moveError == null ? $"已把「{dragged.Name}」移动到「{target.Name}」" : $"移动失败：{moveError}");
                return;
            }

            var paths = await GetStorageItemPathsAsync(e);
            if (paths.Count == 0) return;

            node.IsDragOver = false;
            node.SelectFolder(folder);
            var result = ViewModel.AddPaths(node, paths);
            ShowToast(result.Files + result.Folders == 0
                ? "没有复制任何内容"
                : $"已复制 {result.Files} 个文件 / {result.Folders} 个目录到「{node.AttachmentPathText}」");
        }
        finally
        {
            deferral.Complete();
        }
    }

    /* ==================== 全部附件 ==================== */

    private void OnFileChipClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AttachmentView view)
            OpenWithShell(view.FullPath);
    }

    private void OnFileChipRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AttachmentView view } anchor) return;
        e.Handled = true;

        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("打开", () => OpenWithShell(view.FullPath)));
        menu.Items.Add(MenuItem("重命名…", () =>
            BeginRename("重命名附件", view.SubText, view.Name,
                name => ViewModel.RenameAttachmentAt(view.FullPath, false, name))));
        menu.Items.Add(MenuItem("删除（移到回收站）", async () =>
        {
            if (!await ConfirmAsync("删除附件", $"确定把「{view.Name}」移到回收站吗？")) return;
            ShowToast(ViewModel.DeleteAttachmentAt(view.FullPath, out var error) ? "已移到回收站" : $"删除失败：{error}");
        }));

        menu.ShowAt(anchor, new FlyoutShowOptions { Position = e.GetPosition(anchor) });
    }

    /* ==================== 删除确认 ==================== */

    private async Task ConfirmDeleteProjectAsync(Project project)
    {
        if (!await ConfirmAsync("删除项目",
                $"将删除项目「{project.Name}」的整个文件夹（含全部节点、附件与 .archive.json）。\n文件会移到回收站，可从回收站恢复。"))
            return;

        ShowToast(ViewModel.DeleteProject(project, out var error)
            ? $"项目「{project.Name}」已移到回收站"
            : $"删除失败：{error}");
    }

    private async Task ConfirmDeleteFolderAsync(FolderNode folder)
    {
        if (!await ConfirmAsync("删除文件夹",
                $"将删除文件夹「{folder.Name}」及其中的全部内容（可能包含项目）。\n文件会移到回收站，可从回收站恢复。"))
            return;

        ShowToast(ViewModel.DeleteFolder(folder, out var error)
            ? $"文件夹「{folder.Name}」已移到回收站"
            : $"删除失败：{error}");
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /* ==================== 其它 ==================== */

    private void OnAboutClick(object sender, RoutedEventArgs e)
        => ShowToast("案卷 · 本地优先的项目节点归档（WinUI 3 / .NET 8）");

    private void OpenWithShell(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else
                ShowToast("文件已不存在，请点击刷新或重启程序");
        }
        catch (Exception ex)
        {
            ShowToast($"无法打开：{ex.Message}");
        }
    }

    private void SafeOpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!Directory.Exists(path))
        {
            ShowToast("文件夹不存在，请修改工作区位置或重新创建");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            ShowToast("已在资源管理器中打开");
        }
        catch (Exception ex)
        {
            ShowToast($"无法打开资源管理器：{ex.Message}");
        }
    }

    private void CopyText(string text, string toastPath)
    {
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
            ShowToast($"已复制路径：{toastPath}");
        }
        catch (Exception)
        {
            ShowToast(text);
        }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastHost.Opacity = 1;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /* ==================== 弹窗辅助 ==================== */

    private ContentDialog BuildDialog(string title, object content, string primaryText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primaryText,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        return dialog;
    }

    private static void BindRequired(ContentDialog dialog, TextBox box)
    {
        bool IsValid() => box.Text.Trim().Length > 0;
        dialog.IsPrimaryButtonEnabled = IsValid();
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = IsValid();
    }

    private static StackPanel NewFormPanel() => new()
    {
        Spacing = 8,
        MinWidth = 400
    };

    private static TextBlock HintText(string text) => new()
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Res("TextFillColorTertiaryBrush")
    };

    private static TextBox AddField(StackPanel panel, string label, string value = "", bool multiline = false)
    {
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = Res("TextFillColorSecondaryBrush")
        });

        var box = new TextBox
        {
            Text = value,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 88 : double.NaN
        };
        panel.Children.Add(box);
        return box;
    }

    private static Brush Res(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 128, 128, 128));
}
