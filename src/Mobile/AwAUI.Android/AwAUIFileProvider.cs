using System;
using System.Collections.Generic;
using Android.Content;
using Android.Content.PM;
using Android.Database;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using AwAUI.Mobile;
using AndroidUri = Android.Net.Uri;
using JavaFile = Java.IO.File;

namespace AwAUI.Android;

/// <summary>
/// AwAUI 自带的只读文件提供器：把应用私有目录里的普通文件以 <c>content://&lt;applicationId&gt;.awaui.fileprovider/...</c>
/// 暴露给分享目标（<see cref="AndroidShareService"/>）。
/// <para>
/// 与 AndroidX <c>FileProvider</c> 同样的安全模型：不导出（<c>exported=false</c>），只有收到 <c>FLAG_GRANT_READ_URI_PERMISSION</c>
/// 临时授权的应用能读；只开放下列根目录（相当于 <c>file_paths.xml</c> 中的 <c>cache-path</c> / <c>files-path</c> /
/// <c>external-cache-path</c> / <c>external-files-path</c>，路径都为 <c>.</c>），解析时先求规范路径再校验，符号链接与 <c>..</c> 都逃不出根目录。
/// 后端不引用任何 NuGet 包（MobileArchitectureDependencyTests），所以不继承 AndroidX，而是直接实现 <see cref="ContentProvider"/>；
/// 根目录写在代码里，不需要 XML 资源与 meta-data。
/// </para>
/// <para>
/// 清单条目由 <see cref="ContentProviderAttribute"/> 生成：.NET for Android 构建应用时扫描引用的程序集，自动并入应用清单，
/// <c>${applicationId}</c> 替换为应用包名。授权名与 Java 类名都带 awaui 前缀，不会与应用自己的 FileProvider 冲突。
/// </para>
/// </summary>
[ContentProvider(new[] { "${applicationId}" + AuthoritySuffix }, Name = JavaName, Exported = false, GrantUriPermissions = true)]
public sealed class AwAUIFileProvider : ContentProvider
{
    /// <summary>授权名后缀：完整授权名为 <c>&lt;applicationId&gt;.awaui.fileprovider</c>。</summary>
    public const string AuthoritySuffix = ".awaui.fileprovider";

    /// <summary>清单中的 Java 类名。</summary>
    public const string JavaName = "com.awaui.android.AwAUIFileProvider";

    const string CacheRoot = "cache";
    const string FilesRoot = "files";
    const string ExternalCacheRoot = "external-cache";
    const string ExternalFilesRoot = "external-files";

    static readonly string[] s_defaultColumns = { IOpenableColumns.DisplayName, IOpenableColumns.Size };

    public AwAUIFileProvider()
    {
    }

    AwAUIFileProvider(IntPtr handle, JniHandleOwnership transfer) : base(handle, transfer)
    {
    }

    /// <summary>当前应用的授权名。</summary>
    public static string GetAuthority(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.PackageName + AuthoritySuffix;
    }

    /// <summary>
    /// 把应用私有目录（缓存、文件、外部缓存、外部文件目录）下的已有文件转换为本提供器的 <c>content://</c> URI；
    /// 文件不存在、是目录或不在这些根目录下时返回 null（调用方可先复制到缓存目录）。
    /// </summary>
    public static AndroidUri? GetUriForFile(Context context, string path)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrEmpty(path)) return null;
        string canonical;
        try
        {
            using var file = new JavaFile(path);
            if (!file.IsFile) return null;
            canonical = file.CanonicalPath;
        }
        catch (Java.IO.IOException)
        {
            return null;
        }
        if (!MobileShareLogic.TryMapToRoot(canonical, Roots(context), out string root, out string relative)) return null;

        var builder = new AndroidUri.Builder().Scheme("content")!.Authority(GetAuthority(context))!.AppendPath(root)!;
        foreach (string segment in relative.Split('/'))
            builder.AppendPath(segment);
        return builder.Build();
    }

    /// <summary>根目录名 → 规范绝对路径。外部存储未挂载时对应根目录不存在。</summary>
    internal static List<KeyValuePair<string, string>> Roots(Context context)
    {
        var roots = new List<KeyValuePair<string, string>>(4);
        Add(roots, CacheRoot, context.CacheDir);
        Add(roots, FilesRoot, context.FilesDir);
        Add(roots, ExternalCacheRoot, context.ExternalCacheDir);
        Add(roots, ExternalFilesRoot, context.GetExternalFilesDir(null));
        return roots;

        static void Add(List<KeyValuePair<string, string>> roots, string name, JavaFile? dir)
        {
            if (dir is null) return;
            try
            {
                roots.Add(new KeyValuePair<string, string>(name, dir.CanonicalPath));
            }
            catch (Java.IO.IOException)
            {
            }
        }
    }

    public override bool OnCreate() => true;

    public override void AttachInfo(Context? context, ProviderInfo? info)
    {
        base.AttachInfo(context, info);
        // 与 AndroidX FileProvider 一致：被错误声明为导出或不允许临时授权时直接拒绝启动，避免把私有目录公开
        if (info is not null && info.Exported)
            throw new Java.Lang.SecurityException("AwAUIFileProvider must not be exported");
        if (info is not null && !info.GrantUriPermissions)
            throw new Java.Lang.SecurityException("AwAUIFileProvider must grant URI permissions");
    }

    public override string? GetType(AndroidUri uri)
    {
        var file = Resolve(uri);
        return file is null ? null : MobileFileTypeMapping.GuessMimeType(System.IO.Path.GetExtension(file.Name));
    }

    public override ICursor? Query(AndroidUri uri, string[]? projection, string? selection, string[]? selectionArgs, string? sortOrder)
    {
        using var file = Resolve(uri);
        if (file is null) return null;
        var columns = new List<string>(2);
        var values = new List<Java.Lang.Object>(2);
        foreach (string column in projection ?? s_defaultColumns)
        {
            if (column == IOpenableColumns.DisplayName)
            {
                columns.Add(column);
                values.Add(new Java.Lang.String(file.Name));
            }
            else if (column == IOpenableColumns.Size)
            {
                columns.Add(column);
                values.Add(Java.Lang.Long.ValueOf(file.Length()));
            }
        }
        var cursor = new MatrixCursor(columns.ToArray(), 1);
        cursor.AddRow(values.ToArray());
        return cursor;
    }

    public override ParcelFileDescriptor? OpenFile(AndroidUri uri, string mode)
    {
        // 只读：分享目标拿到的是只读授权，也不允许借 "w" / "rw" 改写应用私有文件
        if (!string.Equals(mode, "r", StringComparison.Ordinal))
            throw new Java.Lang.SecurityException("AwAUIFileProvider is read-only");
        using var file = Resolve(uri) ?? throw new Java.IO.FileNotFoundException(uri.ToString());
        return ParcelFileDescriptor.Open(file, ParcelFileMode.ReadOnly);
    }

    public override AndroidUri? Insert(AndroidUri uri, ContentValues? values) =>
        throw new Java.Lang.UnsupportedOperationException("AwAUIFileProvider is read-only");

    public override int Update(AndroidUri uri, ContentValues? values, string? selection, string[]? selectionArgs) =>
        throw new Java.Lang.UnsupportedOperationException("AwAUIFileProvider is read-only");

    public override int Delete(AndroidUri uri, string? selection, string[]? selectionArgs) =>
        throw new Java.Lang.UnsupportedOperationException("AwAUIFileProvider is read-only");

    /// <summary>URI → 根目录下的已有文件；越界、不存在或不是普通文件时返回 null。</summary>
    JavaFile? Resolve(AndroidUri uri)
    {
        var context = Context;
        if (context is null || uri is null || !string.Equals(uri.Authority, GetAuthority(context), StringComparison.Ordinal))
            return null;
        var roots = Roots(context);
        var names = new List<string>(roots.Count);
        foreach (var root in roots) names.Add(root.Key);
        var segments = uri.PathSegments;
        if (segments is null
            || !MobileShareLogic.TryParseProviderPath(new List<string>(segments), names, out string rootName, out string relative))
            return null;

        string rootPath = roots.Find(r => r.Key == rootName).Value;
        try
        {
            var file = new JavaFile(rootPath, relative);
            // 规范化后（解析符号链接）必须仍在同一个根目录下
            string canonical = file.CanonicalPath;
            if (!MobileShareLogic.TryMapToRoot(canonical, new[] { new KeyValuePair<string, string>(rootName, rootPath) }, out _, out _)
                || !file.IsFile)
            {
                file.Dispose();
                return null;
            }
            return file;
        }
        catch (Java.IO.IOException)
        {
            return null;
        }
    }
}
