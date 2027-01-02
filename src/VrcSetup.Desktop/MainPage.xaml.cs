using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VrcSetup.Core;
using VrcSetup.Infrastructure;
using VrcSetup_Desktop.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace VrcSetup_Desktop;

public sealed partial class MainPage : Page, IDesktopInteraction
{
    private readonly Window window;
    private readonly SemaphoreSlim dialogGate = new(1, 1);
    private bool initialized;
    private bool syncingNavigation;
    private bool informationExpanded;
    private string? expandedImportAnchor;
    private readonly TaskCompletionSource initializedCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Initialized => initializedCompletion.Task;
    public MainViewModel ViewModel { get; }
    internal DelayedToolTips ToolTips { get; }
    public bool SuppressDialogs { get; set; }
    public void CloseApplication() => window.Close();
    public Task<bool> InstallApplicationUpdateAsync(string installer, string result) => ((MainWindow)window).InstallUpdateAsync(installer, result);
    public Task<bool> RestartApplicationAsync() => ((MainWindow)window).RestartForLanguageAsync();
    public MainPage(Window window, VrcSetupApplication app)
    {
        this.window = window;
        InitializeComponent(); ViewModel = new(app, this); DataContext = ViewModel;
        InitializeOpenProjectIndicators();
        AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(DismissInformationOnOutsideClick), true);
        window.Activated += (_, args) => { if (args.WindowActivationState == WindowActivationState.Deactivated && informationExpanded) SetInformationExpanded(false); };
        ToolTips = new(this);
        SizeChanged += (_, _) => ConstrainContent();
        Navigation.DisplayModeChanged += (_, _) => ConstrainContent();
        Navigation.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => ConstrainContent());
        CreateView.SizeChanged += (_, _) => ConstrainForms(); SettingsView.SizeChanged += (_, _) => ConstrainForms();
        ImportQueueList.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(async () => { await Task.Delay(80); KeepExpandedImportVisible(); });
        CreateForm.SizeChanged += (_, _) => ConstrainForms();
        ProjectsView.SizeChanged += (_, _) => ConstrainForms();
        PresetEditor.SizeChanged += (_, _) => ConstrainForms();
        ViewModel.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(ViewModel.CurrentPage)) ShowPage(ViewModel.CurrentPage);
            if (eventArgs.PropertyName == nameof(ViewModel.ImportJobsVisibility) && ViewModel.CurrentPage == "Create") ConstrainForms();
            if (eventArgs.PropertyName == nameof(ViewModel.IsApplyingPackages)) DispatcherQueue.TryEnqueue(() =>
            {
                if (ViewModel.IsApplyingPackages) ApplyCancelButton.Focus(FocusState.Programmatic);
                else if (ViewModel.CurrentPage == "Workspace") WorkspacePackages.Focus(FocusState.Programmatic);
            });
            if (eventArgs.PropertyName == nameof(ViewModel.DeveloperMode)) SyncDiagnosticsTab();
            if (eventArgs.PropertyName == nameof(ViewModel.Theme)) RequestedTheme = ViewModel.Theme == "Dark" ? ElementTheme.Dark : ViewModel.Theme == "Light" ? ElementTheme.Light : ElementTheme.Default;
            if (eventArgs.PropertyName is nameof(ViewModel.CanvasColor) or nameof(ViewModel.SurfaceColor) or nameof(ViewModel.AccentColor) or nameof(ViewModel.StrokeColor) or nameof(ViewModel.IsLoadingSettings)) QueueAppearanceUpdate();
            if (eventArgs.PropertyName == nameof(ViewModel.BuildTarget)) ConstrainForms();
            if (eventArgs.PropertyName == nameof(ViewModel.PackageFile)) DispatcherQueue.TryEnqueue(() =>
            {
                ConstrainForms();
                if (!string.IsNullOrWhiteSpace(ViewModel.PackageFile) && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                {
                    foreach (var element in new FrameworkElement[] { ProjectFields, PackageSetup })
                    {
                        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
                        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
                        animation.InsertKeyFrame(0, 0); animation.InsertKeyFrame(1, 1); animation.Duration = TimeSpan.FromMilliseconds(180);
                        visual.StartAnimation("Opacity", animation);
                    }
                }
            });
            if (eventArgs.PropertyName == nameof(ViewModel.CreationPackageSummary)) DispatcherQueue.TryEnqueue(ConstrainForms);
            if (eventArgs.PropertyName == nameof(ViewModel.ImportJobsVisibility)) DispatcherQueue.TryEnqueue(ConstrainForms);
            if (eventArgs.PropertyName == nameof(ViewModel.PresetCatalogVisibility)) DispatcherQueue.TryEnqueue(ConstrainForms);
            if (eventArgs.PropertyName == nameof(ViewModel.EditingPreset)) DispatcherQueue.TryEnqueue(ConstrainForms);
            if (eventArgs.PropertyName == nameof(ViewModel.LibraryIsList)) DispatcherQueue.TryEnqueue(ConstrainForms);
        };
        Loaded += async (_, _) =>
        {
            if (initialized) return; initialized = true;
            try { await ViewModel.InitializeAsync(); ApplyAppearanceResources(); SyncDiagnosticsTab(); ShowPage(ViewModel.CurrentPage); initializedCompletion.TrySetResult(); }
            catch (Exception error) { initializedCompletion.TrySetException(error); }
        };
    }
    private async void ApplyImportChoicesClicked(object sender, RoutedEventArgs args)
    {
        if (await ShowDialog(new()
        {
            Title = "Apply platform and packages to all files",
            Content = UiText.Text("The other drafts will use these packages and platform. Their names and files will stay as they are."),
            PrimaryButtonText = "Apply", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        }) == ContentDialogResult.Primary)
            ViewModel.ApplyImportChoicesToAll();
    }

    private void SyncDiagnosticsTab()
    {
        if (ViewModel.DeveloperMode && !ActivityTabs.Items.Contains(DiagnosticsTab)) ActivityTabs.Items.Add(DiagnosticsTab);
        else if (!ViewModel.DeveloperMode && ActivityTabs.Items.Contains(DiagnosticsTab)) ActivityTabs.Items.Remove(DiagnosticsTab);
    }
    private void ShowPage(string page)
    {
        if (informationExpanded) SetInformationExpanded(false);
        if (page == "Workspace") ProjectList.SelectedItems.Clear();
        if (page != "Projects") HideProjectDetails();
        ProjectsView.Visibility = page == "Projects" ? Visibility.Visible : Visibility.Collapsed;
        SetOpenProjectTracking(page == "Projects");
        if (page is not ("Create" or "ImportPackages")) importDetail = ImportDetail.None;
        UpdateImportDetailVisibility(page);
        WorkspaceView.Visibility = page == "Workspace" ? Visibility.Visible : Visibility.Collapsed;
        PresetsView.Visibility = page is "Presets" or "ImportPackages" or "NewProject" ? Visibility.Visible : Visibility.Collapsed;
        PresetHeader.Visibility = page == "ImportPackages" ? Visibility.Collapsed : Visibility.Visible;
        if (page == "ImportPackages" && !importEditorOpen)
        {
            SlideImportSurface(PresetsView, forward: true);
            FocusImportControl(ImportEditorBack);
        }
        else if (page == "Create" && importEditorOpen)
        {
            SlideImportSurface(importDetail == ImportDetail.None ? CreateHost : ImportDetailView, forward: false);
            FocusImportControl(importDetail == ImportDetail.Packages ? CustomizePackagesButton : CreationPackagesButton);
        }
        importEditorOpen = page == "ImportPackages";
        ActivityView.Visibility = page == "Activity" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        AnimateNavigation(page);
        syncingNavigation = true;
        try { Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(x => x.Tag?.ToString() == (page is "Workspace" or "Catalog" or "NewProject" ? "Projects" : page == "ImportPackages" ? "Create" : page)); }
        finally { syncingNavigation = false; }
    }
    private async void NavigationInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ViewModel is null || syncingNavigation) return;
        var target = args.IsSettingsInvoked ? "Settings" : (args.InvokedItemContainer as NavigationViewItem)?.Tag as string;
        if (target is null) return;
        await ViewModel.NavigateAsync(target);
        ShowPage(ViewModel.CurrentPage);
    }
    private async void NewProjectClicked(object sender, RoutedEventArgs args)
    {
        await ViewModel.BeginNewProjectAsync();
    }
    private async void ImportSettingsClicked(object sender, RoutedEventArgs args) => await ViewModel.NavigateAsync("Settings");
    private async void ActivityClicked(object sender, RoutedEventArgs args) => await ViewModel.NavigateAsync("Activity");
    private void ConstrainContent()
    {
        var expanded = ActualWidth >= 900;
        var mode = expanded ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact;
        if (Navigation.PaneDisplayMode != mode) { Navigation.PaneDisplayMode = mode; Navigation.IsPaneOpen = expanded; }
        Navigation.OpenPaneLength = Math.Clamp(ActualWidth * 0.16, 168, 192);
        var pane = Navigation.DisplayMode == NavigationViewDisplayMode.Expanded && Navigation.IsPaneOpen
            ? Navigation.OpenPaneLength : Navigation.CompactPaneLength;
        PageContent.MaxWidth = Math.Max(1, ActualWidth - pane);
        InformationLabel.Visibility = Navigation.IsPaneOpen && Navigation.DisplayMode == NavigationViewDisplayMode.Expanded ? Visibility.Visible : Visibility.Collapsed;
        if (informationExpanded && !CanExpandInformationInline()) SetInformationExpanded(false);
        ConstrainForms();
    }
    internal void ToggleInformation()
    {
        if (CanExpandInformationInline()) SetInformationExpanded(!informationExpanded);
        else { SetInformationExpanded(false); Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(InformationItem); }
    }
    private void InformationClicked(object sender, RoutedEventArgs args) => ToggleInformation();
    private void DismissInformationOnOutsideClick(object sender, PointerRoutedEventArgs args)
    {
        if (!informationExpanded) return;
        var element = args.OriginalSource as DependencyObject;
        while (element is not null)
        {
            if (ReferenceEquals(element, InformationItem) || ReferenceEquals(element, InformationPanel)) return;
            element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element);
        }
        SetInformationExpanded(false);
    }
    private bool CanExpandInformationInline()
    {
        if (!Navigation.IsPaneOpen || Navigation.DisplayMode != NavigationViewDisplayMode.Expanded) return false;
        var menus = Navigation.MenuItems.OfType<FrameworkElement>().Sum(x => x.ActualHeight);
        var footer = Navigation.FooterMenuItems.OfType<FrameworkElement>().Sum(x => x.ActualHeight) + InformationItem.ActualHeight + 16;
        var extra = 5 * Math.Max(36, InformationItem.ActualHeight) + 14;
        return Navigation.ActualHeight >= menus + footer + extra + 96;
    }
    private void SetInformationExpanded(bool expanded)
    {
        informationExpanded = expanded;
        AnimateInformation(expanded);
    }
    private void ConstrainForms()
    {
        NewProjectForm.Width = Math.Clamp(PresetEditor.ActualWidth, 280, 560);
        ProjectSearch.Width = Math.Clamp(ProjectsView.ActualWidth - (ViewModel.SelectedProjects.Count >= 2 ? ManageSelectionAction.ActualWidth + 16 : 0), 140, 320);
        ProjectDetailsPanel.Width = Math.Min(360, Math.Max(0, ProjectsView.ActualWidth));
        var stackProjectColumns = ProjectsView.ActualWidth < 640;
        ProjectColumnHeaders.ColumnDefinitions[1].Width = new GridLength(stackProjectColumns ? 0 : 260);
        ProjectColumnHeaders.ColumnDefinitions[2].Width = new GridLength(stackProjectColumns ? 0 : 200);
        Grid.SetRow(ProjectDateSortHeader, stackProjectColumns ? 1 : 0); Grid.SetColumn(ProjectDateSortHeader, stackProjectColumns ? 0 : 1);
        Grid.SetColumnSpan(ProjectDateSortHeader, stackProjectColumns ? 3 : 1);
        if (PresetEditor.ActualWidth > 0) PresetSelector.Width = Math.Clamp(PresetEditor.ActualWidth * .3, 180, 320);
        var stackPresetActions = PresetEditor.ActualWidth < 760;
        Grid.SetRow(PresetActionsHost, stackPresetActions ? 1 : 0);
        Grid.SetColumn(PresetActionsHost, stackPresetActions ? 0 : 2);
        Grid.SetColumnSpan(PresetActionsHost, stackPresetActions ? 3 : 1);
        PresetActionsHost.HorizontalAlignment = stackPresetActions ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        var stackProjectHeader = ProjectsView.ActualWidth < 560;
        Grid.SetRow(ProjectHeaderActions, stackProjectHeader ? 1 : 0);
        Grid.SetColumn(ProjectHeaderActions, stackProjectHeader ? 0 : 1);
        Grid.SetColumnSpan(ProjectHeaderActions, stackProjectHeader ? 3 : 2);
        if (CreateView.ActualWidth > 0)
        {
            // WinUI scrollbars overlay content. Keep a stable gutter even before
            // scrolling becomes necessary, so actions never sit under the thumb.
            CreateLayout.Width = Math.Max(1, Math.Min(780, CreateView.ActualWidth - 48));
            CreateForm.Width = CreateLayout.Width;
            ReviewAction.Width = CreateLayout.Width;
            var hasFile = !string.IsNullOrWhiteSpace(ViewModel.PackageFile);
            var hasJobs = ImportQueueSection.Visibility == Visibility.Visible;
            ProjectFields.Visibility = PackageSetup.Visibility = CreationDestination.Visibility = ImportFileStrip.Visibility =
                hasFile ? Visibility.Visible : Visibility.Collapsed;
            ImportDraftTabs.Visibility = ViewModel.ImportDrafts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SingleImportSource.Visibility = ViewModel.ImportDrafts.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            PackageDropZone.Visibility = hasFile ? Visibility.Collapsed : Visibility.Visible;
            var emptyImport = !hasFile && !hasJobs && ViewModel.ImportErrorVisibility == Visibility.Collapsed;
            ImportPageHeader.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
            PackageDropZone.Width = Math.Min(480, CreateForm.Width);
            PackageDropZone.MinHeight = hasJobs ? 140 : Math.Clamp(CreateView.ActualHeight * .64, 230, 400);
            ImportMark.Visibility = hasJobs ? Visibility.Collapsed : Visibility.Visible;
            DropFileLabel.FontSize = hasJobs ? 18 : 26;
            CreateLayout.Margin = new Thickness(0, emptyImport ? Math.Max(0, (CreateView.ActualHeight - PackageDropZone.MinHeight) * .43) : 0, 0, 0);
            AddImportFilesButton.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
            ImportPrimaryAction.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
            ReviewAction.Visibility = hasFile || ViewModel.ImportErrorVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            ImportQueueSection.Width = CreateLayout.Width;
            // Only the page scrolls; each console retains its own independent viewport.
            foreach (var row in ImportQueueList.Items.OfType<UiImportRow>())
                row.LogHeight = Math.Clamp(CreateHost.ActualHeight * .36, 160, 280);
            var stackFields = CreateForm.Width < 500;
            Grid.SetColumn(PlatformSelector, stackFields ? 0 : 1);
            Grid.SetRow(PlatformSelector, stackFields ? 1 : 0);
            PlatformSelector.HorizontalAlignment = HorizontalAlignment.Left;
            PcPlatformButton.IsChecked = ViewModel.BuildTarget == "StandaloneWindows64";
            QuestPlatformButton.IsChecked = ViewModel.BuildTarget == "Android";
            IosPlatformButton.IsChecked = ViewModel.BuildTarget == "iOS";
        }
        if (SettingsView.ActualWidth > 0) SettingsForm.Width = Math.Max(1, SettingsView.ActualWidth - 24);
    }
    private void ExcludeCreationPackageClicked(object sender, RoutedEventArgs args)
    { if (sender is FrameworkElement { DataContext: UiCreationPackage row }) ViewModel.ExcludeCreationPackage(row); }
    private void IncludeExcludedPackageClicked(object sender, RoutedEventArgs args)
    { if (sender is FrameworkElement { DataContext: UiCreationPackage row }) ViewModel.IncludeExcludedCreationPackage(row); }
    private void ImportPlatformClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string platform }) ViewModel.BuildTarget = platform;
        ConstrainForms();
    }
    private void ImportDraftTabClosed(TabView sender, TabViewTabCloseRequestedEventArgs args)
    { if (args.Item is UiImportDraft draft) ViewModel.RemoveImportDraft(draft); }
    private static T? FindVisualChild<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T element && element.Name == name) return element;
            if (FindVisualChild<T>(child, name) is { } match) return match;
        }
        return null;
    }
    private static T? FindFirstVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindFirstVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }
    private async void AddCreationSuggestionClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiCreationPackage row) await ViewModel.AddCreationSuggestionAsync(row); }
    private async void HistoryLogClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiHistoryEntry row) await ViewModel.OpenHistoryLogAsync(row); }
    private async void HistoryProjectClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiHistoryEntry row) await ViewModel.OpenHistoryProjectAsync(row); }
    private async void HistoryCheckClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiHistoryEntry row) await ViewModel.CheckHistoryProjectAsync(row); }
    private void HistoryHeaderLoaded(object sender, RoutedEventArgs args) => LayoutHistoryHeader(sender);
    private void HistoryHeaderResized(object sender, SizeChangedEventArgs args) => LayoutHistoryHeader(sender);
    private static void LayoutHistoryHeader(object sender)
    {
        if (sender is not Grid grid || grid.FindName("HistoryDate") is not FrameworkElement date || grid.FindName("HistorySummary") is not FrameworkElement summary) return;
        var narrow = grid.ActualWidth < 560;
        Grid.SetRow(date, narrow ? 1 : 0); Grid.SetColumnSpan(summary, narrow ? 2 : 3);
    }
    private async void HistoryRepairClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiHistoryEntry row) await ViewModel.RepairHistoryImportAsync(row); }
    private async void HistoryRestoreClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiHistoryEntry row) await ViewModel.RestoreHistoryBackupAsync(row); }
    private void ProjectsSelected(object sender, SelectionChangedEventArgs args)
    {
        if (ViewModel is null) return;
        ViewModel.SelectedProjects.Clear(); foreach (var selected in ProjectList.SelectedItems.OfType<ProjectSnapshot>()) ViewModel.SelectedProjects.Add(selected); ViewModel.NotifyProjectSelection();
        ProjectColumnHeaders.Padding = new Thickness(ViewModel.HasSelectedProjects ? 48 : 18, 0, 42, 0);
        // A recycled container can outlive its template's Loaded subscription.
        // Reconcile only the realized rows after the native selection settles.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ProjectList.ItemsPanelRoot is not { } panel) return;
            foreach (var item in panel.Children.OfType<ListViewItem>())
            {
                if (item.ContentTemplateRoot is not FrameworkElement surface) continue;
                if (surface.FindName("SelectionHost") is Border { Child: ProjectSelectionIndicator indicator } host)
                    indicator.Attach(host);
                projectRows.Add(surface);
                UpdateProjectOpenIndicator(surface);
            }
        });
        DispatcherQueue.TryEnqueue(ConstrainForms);
    }
    private void ProjectClicked(object sender, ItemClickEventArgs args) { }
    private void ManageSelectionResized(object sender, SizeChangedEventArgs args) => ConstrainForms();
    private async void ProjectPackagesClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is ProjectSnapshot project) await ViewModel.OpenProjectPackagesCommand.ExecuteAsync(project); }
    private void ProjectMoreClicked(object sender, RoutedEventArgs args)
    {
        if (ViewModel.IsClosingApp || sender is not FrameworkElement { DataContext: ProjectSnapshot project } anchor) return;
        var menu = new MenuFlyout();
        var restore = new MenuFlyoutItem { Text = UiText.Text("Restore backup") };
        restore.Click += async (_, _) =>
        {
            await ViewModel.RefreshSavedHistoryAsync();
            if (ViewModel.IsClosingApp) return;
            if (ViewModel.LatestProjectBackup(project) is { } backup) await ViewModel.RestoreHistoryBackupAsync(backup);
            else await ShowDialog(new() { Title = "Restore backup", Content = UiText.Text("No backup is available for this project."), CloseButtonText = "Close" });
        };
        var details = new MenuFlyoutItem { Text = UiText.Text("Project details") };
        details.Click += (_, _) => ShowProjectDetails(project);
        var copyPath = new MenuFlyoutItem { Text = UiText.Text("Copy path") };
        copyPath.Click += (_, _) => CopyProjectPath(project);
        var pin = new MenuFlyoutItem { Text = UiText.Text(ViewModel.IsProjectPinned(project) ? "Unpin project" : "Pin project") };
        pin.Click += async (_, _) => await ViewModel.ToggleProjectPinAsync(project);
        menu.Items.Add(details);
        menu.Items.Add(pin);
        menu.Items.Add(copyPath);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(restore);
        menu.ShowAt(anchor);
    }
    private FrameworkElement? projectDetailsInvoker;

    private void ShowProjectDetailsClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ProjectSnapshot project } anchor)
        {
            projectDetailsInvoker = anchor;
            ShowProjectDetails(project);
        }
    }

    private void ShowProjectDetails(ProjectSnapshot project)
    {
        ProjectDetailsPanel.DataContext = project;
        ProjectDetailsPanel.Visibility = Visibility.Visible;
        CloseProjectDetails.Focus(FocusState.Programmatic);
    }

    private void HideProjectDetails()
    {
        ProjectDetailsPanel.Visibility = Visibility.Collapsed;
        ProjectDetailsPanel.DataContext = null;
        projectDetailsInvoker = null;
    }

    private void CloseProjectDetailsClicked(object sender, RoutedEventArgs args)
    {
        var invoker = projectDetailsInvoker;
        HideProjectDetails();
        if (invoker?.IsLoaded == true) invoker.Focus(FocusState.Programmatic);
    }

    private void CopyProjectPathClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ProjectSnapshot project }) CopyProjectPath(project);
    }

    private void CopyProjectPath(ProjectSnapshot project)
    {
        var data = new DataPackage();
        data.SetText(project.Path);
        Clipboard.SetContent(data);
        ViewModel.NotifyProjectPathCopied();
    }

    private async void ProjectAttentionClicked(object sender, RoutedEventArgs args)
    {
        if (ViewModel.IsClosingApp || (sender as FrameworkElement)?.DataContext is not ProjectSnapshot project) return;
        await ViewModel.RefreshSavedHistoryAsync();
        if (ViewModel.IsClosingApp) return;
        if (ViewModel.ActiveImportForProject(project) is not null)
        {
            var action = await ShowDialog(CreateActiveImportDialog());
            if (action == ContentDialogResult.Primary && !ViewModel.IsClosingApp) await ViewModel.NavigateAsync("Create");
            return;
        }
        var recovery = ViewModel.RecoverableImportForProject(project);
        if (recovery?.HasCompilationBlock == true)
        {
            var scriptChoice = await ShowDialog(new() { Title = "Script errors in Unity", Content = new UiImportRow(recovery).Message,
                PrimaryButtonText = "Open in Unity", SecondaryButtonText = "Continue import", CloseButtonText = "Close", DefaultButton = ContentDialogButton.Primary });
            if (scriptChoice == ContentDialogResult.Primary) await ViewModel.LaunchProjectCommand.ExecuteAsync(project);
            if (scriptChoice == ContentDialogResult.Secondary) await ViewModel.RecoverProjectImportAsync(project, recovery.Id);
            return;
        }
        var registration = ViewModel.PendingRegistrationForProject(project);
        var orphan = recovery is null && registration is null ? await ViewModel.OrphanRecoveryForProjectAsync(project) : null;
        if (ViewModel.IsClosingApp) return;
        if (project.CreatorCompanionUnknown && !project.Incomplete && project.MissingPackages.Length == 0)
        {
            await ShowDialog(new() { Title = "Project needs attention", Content = ProjectAttentionConverter.Description(project), CloseButtonText = "Close" });
            return;
        }
        var backup = ViewModel.LatestProjectBackup(project);
        object content = ProjectAttentionConverter.Description(project);
        if (project.InitializationPending && recovery is null && orphan is null && registration is null)
            content = UiText.Text("The import details are unavailable. You can select a package and start a new project. The existing folder and its edits stay where they are; they will not be copied.");
        if (recovery is not null || orphan is not null)
        {
            var details = new StackPanel { Spacing = 8 };
            details.Children.Add(new TextBlock { Text = UiText.Text("This import did not finish. You can continue from here."), TextWrapping = TextWrapping.Wrap });
            var recoverySource = recovery?.Source ?? orphan!;
            if (!recoverySource.EmptyProject)
            {
                var source = new TextBlock { Text = System.IO.Path.GetFileName(recoverySource.UnityPackagePath), TextWrapping = TextWrapping.Wrap, Opacity = .7 };
                ToolTipService.SetToolTip(source, recoverySource.UnityPackagePath);
                details.Children.Add(source);
            }
            content = details;
        }
        var choice = await ShowDialog(new() { Title = "Project needs attention", Content = content,
            PrimaryButtonText = recovery is not null ? new UiHistoryEntry(recovery).RepairLabel : orphan is not null ? "Continue import" : registration is not null ? "Add to Creator Companion" : project.InitializationPending ? "Start a new import" : project.PackageRetrySafe && project.MissingPackages.Length > 0 ? "Try again" : "Review packages",
            SecondaryButtonText = backup is not null ? "Restore backup" : project.InitializationPending && recovery is null && orphan is null && registration is null ? "Open logs" : "",
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close });
        if (choice == ContentDialogResult.Secondary && backup is not null) { await ViewModel.RestoreHistoryBackupAsync(backup); return; }
        if (choice == ContentDialogResult.Secondary && project.InitializationPending && recovery is null && orphan is null && registration is null)
        { ViewModel.OpenLogsCommand.Execute(null); return; }
        if (choice == ContentDialogResult.Primary)
        {
            if (recovery is not null) { await ViewModel.RecoverProjectImportAsync(project, recovery.Id); return; }
            if (orphan is not null) { await ViewModel.ResumeOrphanImportAsync(project, orphan); return; }
            if (registration is not null) { await ViewModel.RetryCreatorCompanionAsync(new(registration)); return; }
            if (project.InitializationPending) { await ViewModel.StartNewImportForUnrecoverableProjectAsync(project); return; }
            if (ViewModel.IsClosingApp || ViewModel.RecoverableImportForProject(project) is not null) return;
            ViewModel.ReserveExplicitPackageRetry(project);
            await ViewModel.OpenProjectPackagesCommand.ExecuteAsync(project);
            if (project.PackageRetrySafe && project.MissingPackages.Length > 0 && ViewModel.WorkspaceMatchesProject(project)) await ViewModel.RetryMissingPackagesCommand.ExecuteAsync(null);
        }
    }
    private async void ProjectOpenClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is ProjectSnapshot project) await ViewModel.LaunchProjectCommand.ExecuteAsync(project); }
    private async void PackageDoubleTapped(object sender, DoubleTappedRoutedEventArgs args) => await ViewModel.ChooseVersionCommand.ExecuteAsync(null);
    private async void ProjectSortClicked(object sender, RoutedEventArgs args)
    {
        if ((sender as FrameworkElement)?.Tag is not string column || ViewModel.IsBusy) return;
        var selected = ProjectList.SelectedItems.OfType<ProjectSnapshot>().Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await ViewModel.CycleProjectSortAsync(column);
        foreach (var project in ViewModel.Projects.Where(x => selected.Contains(x.Path))) ProjectList.SelectedItems.Add(project);
    }
    private void ErrorClosed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.DismissErrorCommand.Execute(null);
    private void VersionSelectorLoaded(object sender, RoutedEventArgs args)
    { if (sender is PackageVersionSelector selector) { selector.VersionSource = ViewModel.LoadVersionsAsync; selector.CachedSource = ViewModel.CachedVersions; selector.PreviewSource = ViewModel.LoadPreviewVersionsAsync; selector.RefreshPreview(); } }
    private async void ReviewSuggestionsClicked(object sender, RoutedEventArgs args)
    {
        if (ViewModel.IsClosingApp || ViewModel.IsInspectingPackage) return;
        CloseImportDetails();
        try
        {
            var snapshot = ViewModel.CreateSuggestionReview();
            var review = new SuggestionReviewDialog(snapshot, ViewModel.LoadPreviewVersionsAsync);
            if (await ShowDialog(review.Dialog) == ContentDialogResult.Primary && !ViewModel.ApplySuggestionReview(snapshot, review.Result()))
                ViewModel.ImportError = "The selection changed. Review the suggested packages again.";
        }
        catch (Exception error)
        {
            ViewModel.Application.Diagnostics.Write("Suggested package review", error.Message, error);
            ViewModel.ImportError = UserErrors.Message(error);
            ViewModel.ImportErrorNeedsDiagnostics = true;
        }
    }
    private void PresetVersionPicked(object? sender, string version)
    { if ((sender as FrameworkElement)?.DataContext is UiPackageRow row) PackageScrollStability.Run(sender as FrameworkElement, () => ViewModel.StagePresetVersion(row.Id, version)); }
    private void WorkspaceVersionPicked(object? sender, string version)
    { if ((sender as FrameworkElement)?.DataContext is PackageWorkspaceRow row) PackageScrollStability.Run(sender as FrameworkElement, () => ViewModel.StageWorkspaceVersion(row.Id, version)); }
    private void WorkspaceToggleClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is PackageWorkspaceRow row) PackageScrollStability.Run(sender as FrameworkElement, () => ViewModel.ToggleWorkspacePackage(row)); }
    private void PresetRemoveClicked(object sender, RoutedEventArgs args) => PackageScrollStability.Run(sender as FrameworkElement, () => ViewModel.RemovePresetPackageCommand.Execute((sender as FrameworkElement)?.DataContext as UiPackageRow));
    private void LibraryAddClicked(object sender, RoutedEventArgs args) => ViewModel.AddLibraryPackageCommand.Execute((sender as FrameworkElement)?.DataContext as UiPackageRow);
    private async void PackageStarClicked(object sender, RoutedEventArgs args) => await ViewModel.TogglePackageFavoriteCommand.ExecuteAsync((sender as FrameworkElement)?.DataContext as UiPackageRow);
    private bool importDragActive;
    private void PackageDragLeave(object sender, DragEventArgs args) => UpdateImportDragVisual(false);

    private void UpdateImportDragVisual(bool active)
    {
        if (importDragActive == active) return;
        importDragActive = active;
        DragHighlight.Opacity = active ? 1 : 0;
        if (!MotionEnabled) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(ImportMark);
        visual.CenterPoint = new(38, 38, 0);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1, active ? new(1.09f, 1.09f, 1) : new(1, 1, 1));
        animation.Duration = TimeSpan.FromMilliseconds(160);
        visual.StartAnimation("Scale", animation);
    }

    private void PackageDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = UiText.Text("Import package");
        args.DragUIOverride.IsCaptionVisible = true;
        UpdateImportDragVisual(true);
    }

    private async void ImportFilesClicked(object sender, RoutedEventArgs args)
    {
        if (!await ViewModel.NavigateAsync("Create")) return;
        var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(".unitypackage");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        var files = await picker.PickMultipleFilesAsync();
        ViewModel.StageImportFiles(files.Select(x => x.Path));
    }
    private async void ImportFilesDropped(object sender, DragEventArgs args)
    {
        UpdateImportDragVisual(false);
        args.Handled = true;
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var files = await args.DataView.GetStorageItemsAsync();
        ViewModel.StageImportFiles(files.Select(x => x.Path));
    }
    private async void ImportDetailsExpanded(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (sender.DataContext is UiImportRow row)
        {
            expandedImportAnchor = row.Id;
            row.DetailsOpen = true; ConstrainForms(); AnimateImportDetails(sender);
            await ViewModel.RefreshImportLogAsync(row, true);
            // Wait for the native expansion before positioning its header in the page.
            await Task.Delay(350);
            if (row.DetailsOpen) KeepExpandedImportVisible();
        }
    }
    private void KeepExpandedImportVisible()
    {
        if (expandedImportAnchor is null) return;
        for (var i = 0; i < ImportQueueList.Items.Count; i++)
        {
            if (ImportQueueList.Items[i] is not UiImportRow { DetailsOpen: true } row || row.Id != expandedImportAnchor ||
                ImportQueueList.ContainerFromIndex(i) is not DependencyObject container ||
                FindFirstVisualChild<Expander>(container) is not { } expander) continue;
            var top = expander.TransformToVisual(CreateView).TransformPoint(new(0, 0)).Y;
            var headerHeight = FindVisualChild<FrameworkElement>(expander, "ExpanderHeader")?.ActualHeight ?? 100;
            // Keep the header, not the bottom of a tall console, in view.
            if (top < 0 || top + Math.Min(expander.ActualHeight, Math.Max(headerHeight, CreateView.ViewportHeight - 24)) > CreateView.ViewportHeight)
                CreateView.ChangeView(null, Math.Clamp(CreateView.VerticalOffset + top - 12, 0, CreateView.ScrollableHeight), null, true);
            break;
        }
    }
    private void ImportExpanderLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Expander expander)
        {
            if (FindVisualChild<Border>(expander, "ExpanderContent") is { } border)
            { border.BorderThickness = new Thickness(0); border.Padding = new Thickness(0); }
            expander.Unloaded -= ImportExpanderUnloaded;
            expander.Unloaded += ImportExpanderUnloaded;
        }
    }
    private void ImportDetailsCollapsed(object sender, object args)
    {
        if (sender is not Expander { DataContext: UiImportRow row } expander) return;
        if (expandedImportAnchor == row.Id) expandedImportAnchor = null;
        StopImportDetailsMotion(expander); row.DetailsOpen = false; ConstrainForms();
    }
    private async void OpenCompletedImportClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: UiImportRow row })
            await ViewModel.OpenCompletedImportAsync(row);
    }

    private async void ImportPauseClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) await ViewModel.PauseImportAsync(row); }
    private async void ImportLimitChanged(object sender, SelectionChangedEventArgs args)
    { if (sender is ComboBox { SelectedValue: int value }) await ViewModel.SetImportLimitAsync(value); }
    private void ImportLogClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) ViewModel.OpenImportLog(row); }
    private async void ImportRecoverClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) await ViewModel.RecoverImportAsync(row); }
    private async void ImportSaveHistoryClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) await ViewModel.RetryImportHistorySaveAsync(row); }
    private async void ImportRegisterClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) await ViewModel.RetryCreatorCompanionAsync(row); }
    private async void ImportDiscardClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) await ViewModel.DiscardImportAsync(row); }
    private async void ImportDismissClicked(object sender, RoutedEventArgs args)
    { if ((sender as FrameworkElement)?.DataContext is UiImportRow row) await ViewModel.DismissImportAsync(row); }
    public async Task<string?> PickFileAsync(string extension)
    {
        var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        return (await picker.PickSingleFileAsync())?.Path;
    }
    public async Task<string?> SaveFileAsync(string name, string extension)
    {
        var picker = new FileSavePicker { SuggestedFileName = name };
        picker.FileTypeChoices.Add(UiText.Text(extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ? "Log archive" : "Preset"), new[] { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        return (await picker.PickSaveFileAsync())?.Path;
    }
    public async Task<string?> ResolveSettingsAsync()
    {
        var result = await ShowDialog(new() { Title = "Unsaved settings", Content = UiText.Text("Save your settings before leaving?"), PrimaryButtonText = "Save", SecondaryButtonText = "Discard", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary });
        return result == ContentDialogResult.Primary ? "Save" : result == ContentDialogResult.Secondary ? "Discard" : null;
    }
    public async Task<string?> ResolveChangesAsync(string title, string action)
    {
        var result = await ShowDialog(new() { Title = title, PrimaryButtonText = action, SecondaryButtonText = "Discard and leave", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary });
        return result == ContentDialogResult.Primary ? "Save" : result == ContentDialogResult.Secondary ? "Discard" : null;
    }
    public async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker(); picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        return (await picker.PickSingleFolderAsync())?.Path;
    }
    internal static ContentDialog CreateActiveImportDialog() => new() { Title = "Import in progress.",
        Content = UiText.Text("This project is still being prepared. You can follow its progress in Import package."),
        PrimaryButtonText = "View import", CloseButtonText = "Close", DefaultButton = ContentDialogButton.Primary };
    internal async Task<ContentDialogResult> ShowDialog(ContentDialog dialog)
    {
        await dialogGate.WaitAsync();
        try { dialog.XamlRoot = XamlRoot; dialog.RequestedTheme = RequestedTheme; dialog.PrimaryButtonStyle ??= (Style)Resources["ActionButton"]; dialog.CloseButtonStyle ??= (Style)Resources["QuietButton"]; if (dialog.Title is string title) dialog.Title = UiText.Text(title); dialog.PrimaryButtonText = UiText.Text(dialog.PrimaryButtonText); dialog.SecondaryButtonText = UiText.Text(dialog.SecondaryButtonText); dialog.CloseButtonText = UiText.Text(dialog.CloseButtonText); return await dialog.ShowAsync(); }
        finally { dialogGate.Release(); }
    }
    public async Task<bool> ConfirmAsync(string title, string content, string action) => await ShowDialog(new()
    { Title = title, Content = new ScrollViewer { MaxHeight = 360, Content = new TextBlock { Text = UiText.Text(content), TextWrapping = TextWrapping.Wrap, MaxWidth = 500 } }, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close }) == ContentDialogResult.Primary;
    public async Task ShowErrorAsync(string message)
    { if (!SuppressDialogs) await ShowDialog(new() { Title = "Action could not complete", Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, IsTextSelectionEnabled = true }, CloseButtonText = "Back" }); }
    public async Task ShowUpdateInfoAsync(string details)
    {
        if (SuppressDialogs) return;
        var result = await ShowDialog(new() { Title = "Update details", Content = new ScrollViewer { MaxHeight = 320, Content = new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxWidth = 520 } }, PrimaryButtonText = "Export diagnostics", SecondaryButtonText = "Contact", CloseButtonText = "Close" });
        if (result == ContentDialogResult.Primary) await ViewModel.ExportLogsCommand.ExecuteAsync(null);
        else if (result == ContentDialogResult.Secondary) ViewModel.ContactSupportCommand.Execute(null);
    }
    public async Task<string?> TextAsync(string title, string initial = "")
    {
        var field = new TextBox { Text = initial, MinWidth = 360 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, title);
        var dialog = new ContentDialog { Title = title, Content = field, PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        dialog.Opened += (_, _) => { field.Focus(FocusState.Programmatic); field.SelectAll(); };
        return await ShowDialog(dialog) == ContentDialogResult.Primary ? field.Text.Trim() : null;
    }
    public async Task<string?> ChooseAsync(string title, string[] items)
    {
        if (items.Length == 0) { await ShowErrorAsync("No items available."); return null; }
        var list = new ListView { ItemsSource = items, SelectedIndex = 0, MaxHeight = 340, MinWidth = 400 };
        var filter = new TextBox { PlaceholderText = "Filter" };
        var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(filter); panel.Children.Add(list);
        var dialog = new ContentDialog { Title = title, Content = panel, PrimaryButtonText = "Choose", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        filter.TextChanged += (_, _) => { list.ItemsSource = items.Where(x => x.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)).ToArray(); if (list.Items.Count > 0) list.SelectedIndex = 0; };
        return await ShowDialog(dialog) == ContentDialogResult.Primary ? list.SelectedItem?.ToString() : null;
    }
    public async Task<string[]?> ChooseManyAsync(string title, string[] items)
    {
        var list = new ListView { ItemsSource = items, SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 340, MinWidth = 400 };
        var dialog = new ContentDialog { Title = title, Content = list, PrimaryButtonText = "Add selected", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        return await ShowDialog(dialog) == ContentDialogResult.Primary ? list.SelectedItems.OfType<string>().ToArray() : null;
    }
    public async Task<string?> VersionAsync(string package, string[] versions, string current)
    {
        var picker = new VersionPickerDialog(package, versions, current);
        return await ShowDialog(picker.Dialog) == ContentDialogResult.Primary ? picker.Result : null;
    }
    public async Task<string[]?> ChooseProjectsAsync(string title, ProjectSnapshot[] projects, string[] selected)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, ItemsSource = projects.Select(x => x.Name + " · " + x.Path).ToArray(), MaxHeight = 340, MinWidth = 400 };
        for (var i = 0; i < projects.Length; i++) if (selected.Contains(projects[i].Path, StringComparer.OrdinalIgnoreCase)) list.SelectedItems.Add(list.Items[i]);
        if (await ShowDialog(new() { Title = title, Content = list, PrimaryButtonText = "Use projects", CloseButtonText = "Cancel" }) != ContentDialogResult.Primary) return null;
        return list.SelectedItems.Cast<string>().Select(x => projects.First(p => p.Name + " · " + p.Path == x).Path).ToArray();
    }
    public async Task<bool> ReviewAsync(OperationPlan plan)
    {
        if (plan.Projects.Length > 0 && plan.Projects.All(x => x.Creation is not null || x.RecoverySource is not null))
        {
            var recap = new StackPanel { Spacing = 14, MaxWidth = 440 };
            foreach (var project in plan.Projects)
            {
                var platform = (project.Creation ?? project.RecoverySource)!.BuildTarget switch { "Android" => "Android / Quest", "iOS" => "iOS", _ => "Windows" };
                var row = new StackPanel { Spacing = 4 };
                row.Children.Add(new TextBlock { Text = project.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(new TextBlock { Text = UiText.Text(project.RecoverySource is null ? "Create a new project" : "Complete existing project") + " · " + platform, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
                if (project.RecoverySource is not null) row.Children.Add(new TextBlock { Text = UiText.Text("Add missing assets from the package. Files already in the project stay unchanged."), Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
                var folder = new HyperlinkButton { Content = project.Path, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 420 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(folder, UiText.Text("Open project folder") + ": " + project.Path);
                folder.Content = new TextBlock { Text = project.Path, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
                folder.Click += async (_, _) => { var path = Directory.Exists(project.Path) ? project.Path : Path.GetDirectoryName(project.Path); if (path is not null && Directory.Exists(path)) await Windows.System.Launcher.LaunchFolderPathAsync(path); };
                row.Children.Add(folder);
                if (project.RecoverySource is null) row.Children.Add(new TextBlock { Text = (string.IsNullOrWhiteSpace(project.PresetName) || project.PresetName == "My default packages" ? UiText.Text("Default") : project.PresetName) + " · " + string.Format(UiText.Text("{0} packages"), project.DesiredPolicy.Count), TextWrapping = TextWrapping.Wrap });
                recap.Children.Add(row);
            }
            var existingOnly = plan.Projects.All(x => x.RecoverySource is not null);
            return await ShowDialog(new() { Title = UiText.Text(existingOnly ? "Complete existing project" : "Import project"), Content = new ScrollViewer { Content = recap, MaxHeight = 360 }, PrimaryButtonText = UiText.Text(existingOnly ? "Complete project" : "Import"), CloseButtonText = UiText.Text("Back"), DefaultButton = ContentDialogButton.Close }) == ContentDialogResult.Primary;
        }
        var stack = new StackPanel { Spacing = 14, MaxWidth = 600 };
        if (plan.Projects.All(x => !x.HasChanges)) stack.Children.Add(new TextBlock { Text = UiText.Text("The selected versions are already installed."), TextWrapping = TextWrapping.Wrap });
        foreach (var group in PackageReview.Group(plan))
        {
            var names = string.Join(", ", group.Projects.Select(x => x.Name));
            var section = new StackPanel { Spacing = 8 };
            var header = new TextBlock { Text = group.Projects.Length == plan.Projects.Length && plan.Projects.Length > 1 ? UiText.Text("All projects") + $" ({plan.Projects.Length})" : names, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            ToolTipService.SetToolTip(header, string.Join(Environment.NewLine, group.Projects.Select(x => x.Path))); section.Children.Add(header);
            foreach (var change in group.Changes)
            {
                var name = ViewModel.PackageDisplayName(change.Id);
                var text = change.Kind switch
                {
                    ChangeKind.Add => $"{UiText.Text("Add")} {name} · {change.ResolvedVersion}",
                    ChangeKind.Remove => $"{UiText.Text("Remove")} {name} · {change.InstalledVersion}",
                    _ when change.InstalledVersion == change.ResolvedVersion => $"{UiText.Text("Repair")} {name} · {change.ResolvedVersion}",
                    _ => $"{name} · {change.InstalledVersion} → {change.ResolvedVersion}"
                };
                section.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            }
            stack.Children.Add(section);
        }
        foreach (var project in plan.Projects)
        {
            if (project.Creation is { } create)
            {
                stack.Children.Add(new TextBlock { Text = "Create from " + create.UnityPackagePath, TextWrapping = TextWrapping.Wrap });
                stack.Children.Add(new TextBlock { Text = "Unity: " + create.BuildTarget + " · Publish: " + string.Join(", ", create.PublishingPlatforms), TextWrapping = TextWrapping.Wrap });
            }
            foreach (var import in project.ExtraImports.Concat(project.Creation?.ExtraImports ?? [])) stack.Children.Add(new TextBlock { Text = project.Name + " · Import: " + Path.GetFileName(import), TextWrapping = TextWrapping.Wrap });
        }
        var legacy = plan.Projects.Where(x => x.NeedsEasyLoginRepository && Directory.Exists(Path.Combine(x.Path, "Assets", "EASY LOGIN"))).ToArray();
        if (legacy.Length > 0) stack.Children.Add(new TextBlock { Text = UiText.Text("Easy Login will be updated: ") + string.Join(", ", legacy.Select(x => x.Name)), TextWrapping = TextWrapping.Wrap });
        if (plan.Projects.Any(x => x.Creation is not null) && ViewModel.InspectionReviewNote.Length > 0) stack.Children.Add(new TextBlock { Text = ViewModel.InspectionReviewNote, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog { Title = "Review changes", Content = new ScrollViewer { Content = stack, MaxHeight = 430 }, PrimaryButtonText = plan.Projects.Any(x => x.Creation is not null) ? "Create project" : "Apply changes", CloseButtonText = "Back", DefaultButton = ContentDialogButton.Close };
        return await ShowDialog(dialog) == ContentDialogResult.Primary;
    }
    public async Task<Dictionary<string, string>?> EditPackagesAsync(string title, Dictionary<string, string> packages, AppConfiguration config, PackageDefinition[] known,
        Func<string, CancellationToken, Task<PackageDefinition[]>> search, Func<string, CancellationToken, Task<string[]>> versions, PackageInspectionReport? inspection = null, Func<string, CancellationToken, Task<string[]>>? preview = null)
    {
        using var editor = new PackageSetDialog(title, packages, config, known, search, versions, inspection, preview);
        await ShowDialog(editor.Dialog);
        return editor.Accepted ? editor.Result() : null;
    }
}
