using System;
using System.Collections.Generic;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace WorkspaceApp;

public partial class Shell
{
    const string PageDashboard = "dashboard";
    const string PageProjects = "projects";

    readonly State<string?> _pageId = new((string?)null);
    readonly State<bool?> _dark = new((bool?)null);
    readonly State<bool> _mobileOpen = new(false);
    readonly State<List<ProjectRecord>> _projects = new(SeedWorkspaceData.CreateProjects());
    readonly State<List<NotificationRecord>> _notifications = new(SeedWorkspaceData.CreateNotifications());
    readonly ToastStore _toasts = new();

    public string? InitialPage { get; set; }
    public bool InitialDark { get; set; }
    public bool ShowCustomChrome { get; set; }

    string ActivePageId => _pageId.Value ?? ResolveInitialPage();
    bool IsDark => _dark.Value ?? InitialDark;

    string ResolveInitialPage()
    {
        if (!string.IsNullOrEmpty(InitialPage))
        {
            var items = SeedWorkspaceData.NavItems;
            for (int i = 0; i < items.Count; i++)
                if (items[i].Id == InitialPage) return InitialPage!;
        }
        return PageDashboard;
    }

    protected override void OnMount() => ApplyTheme();

    string CurrentTitle
    {
        get
        {
            string id = ActivePageId;
            var items = SeedWorkspaceData.NavItems;
            for (int i = 0; i < items.Count; i++)
                if (items[i].Id == id) return items[i].Title;
            return "Dashboard";
        }
    }

    int UnreadCount
    {
        get
        {
            var list = _notifications.Value;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Unread) count++;
            return count;
        }
    }

    void Navigate(string pageId)
    {
        _pageId.Value = pageId;
        _mobileOpen.Value = false;
    }

    void ToggleTheme()
    {
        _dark.Value = !IsDark;
        ApplyTheme();
    }

    void ApplyTheme()
    {
        if (Root is { } root) ShadcnTheme.SetDark(root, IsDark);
    }

    void OnNotificationsOpen(bool open)
    {
        if (!open || UnreadCount == 0) return;
        var prev = _notifications.Value;
        var next = new List<NotificationRecord>(prev.Count);
        for (int i = 0; i < prev.Count; i++)
            next.Add(prev[i] with { Unread = false });
        _notifications.Value = next;
    }

    void Notify(string title, string detail) =>
        _toasts.Show(new ToastOptions { Title = title, Description = detail, Variant = ToastVariant.Info });

    void AddProject(ProjectRecord project)
    {
        _projects.Update(list =>
        {
            var next = new List<ProjectRecord>(list.Count + 1) { project };
            next.AddRange(list);
            return next;
        });
    }

    void DeleteProject(string id)
    {
        _projects.Update(list =>
        {
            var next = new List<ProjectRecord>(list.Count);
            for (int i = 0; i < list.Count; i++)
                if (list[i].Id != id) next.Add(list[i]);
            return next;
        });
    }
}
