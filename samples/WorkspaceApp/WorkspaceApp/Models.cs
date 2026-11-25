using System;
using System.Collections.Generic;
using AwAUI.Icons.Lucide;
using AwAUI.Svg;

namespace WorkspaceApp;

public sealed record NavEntry(string Id, string Title, SvgDocument Icon, string? Badge = null);

public sealed record ProjectRecord(string Id, string Name, string Owner, string Status, int Progress, string Target);

public sealed record MilestoneRecord(string Id, string Date, string Title, string Owner, string State);

public sealed record NotificationRecord(string Id, string Title, string Detail, string Time, bool Unread);

public static class SeedWorkspaceData
{
    public static readonly IReadOnlyList<NavEntry> NavItems =
    [
        new("dashboard", "Dashboard", LucideIcons.LayoutDashboard),
        new("projects", "Projects", LucideIcons.Folder, "6"),
        new("schedule", "Schedule", LucideIcons.Calendar),
        new("settings", "Settings", LucideIcons.Settings),
    ];

    public static List<ProjectRecord> CreateProjects() =>
    [
        new("p-01", "Atlas Design System", "Lin Mei", "Active", 84, "Desktop + Web"),
        new("p-02", "Metal & D3D11 Compositor", "Carlos Ruiz", "In Review", 68, "GPU RHI"),
        new("p-03", "WASM WebGL2 Bridge", "David Okafor", "Active", 52, "Browser"),
        new("p-04", "Fluent DataGrid v2", "Hannah Kim", "Shipped", 100, "Controls"),
        new("p-05", "Remote DevTools Transport", "Sofia Novak", "Active", 75, "Diagnostics"),
        new("p-06", "NativeAOT Size Budget", "Alex Rivera", "Planning", 25, "Tooling"),
    ];

    public static readonly IReadOnlyList<MilestoneRecord> Milestones =
    [
        new("m-1", "2026-11-25", "Multi-head samples architecture ship", "Alex Rivera", "On Track"),
        new("m-2", "2026-12-03", "Scene compositor PaintPass integration", "Carlos Ruiz", "In Progress"),
        new("m-3", "2026-12-12", "Wayland + EGL presentation verification", "Lin Mei", "Scheduled"),
    ];

    public static List<NotificationRecord> CreateNotifications() =>
    [
        new("n-1", "CI passed on 3 platforms", "Ubuntu, Windows, and macOS smoke suites green.", "2m ago", true),
        new("n-2", "ShadcnGallery updated", "All pages now render directly from embedded .awaui source.", "18m ago", true),
        new("n-3", "NativeAOT size check", "HelloWorld published cleanly with 0 trim warnings.", "1h ago", false),
    ];
}
