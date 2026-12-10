using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace AISwitcher;

internal static class SpotlightShell
{
    private const uint FileSystemPath = 0x80058000, DesktopAbsoluteParsing = 0x80028000;
    private const uint IconOnly = 0x4;
    private static readonly Guid AppsFolder = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
    private static readonly Guid EnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    private static readonly Guid ShellItemId = typeof(IShellItem).GUID;
    private static readonly Guid EnumItemsId = typeof(IEnumShellItems).GUID;
    private static readonly Native.PROPERTYKEY LinkTarget = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
    private static readonly Native.PROPERTYKEY LinkArguments = new(new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), 100);

    public static Task<T> RunAsync<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { result.SetResult(action()); }
            catch (OperationCanceledException ex) { result.SetCanceled(ex.CancellationToken); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true, Name = "Spotlight Shell" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    public static IEnumerable<AppEntry> Apps(CancellationToken cancellation)
    {
        Marshal.ThrowExceptionForHR(SHGetKnownFolderItem(AppsFolder, 0, IntPtr.Zero, ShellItemId, out var folder));
        try
        {
            Marshal.ThrowExceptionForHR(folder.BindToHandler(IntPtr.Zero, EnumItems, EnumItemsId, out var items));
            try
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int hr = items.Next(1, out var item, out uint fetched);
                    Marshal.ThrowExceptionForHR(hr);
                    if (fetched == 0) break;
                    AppEntry? entry = null;
                    try
                    {
                        string name = Name(item, 0);
                        string appId = Property(item, Native.AppUserModelIdKey);
                        string parsing = Name(item, DesktopAbsoluteParsing);
                        string path = Name(item, FileSystemPath);
                        if (path.Length == 0) path = Property(item, LinkTarget);
                        if (appId.Length > 0 || parsing.Length > 0)
                            entry = new(name, AppSource.Shell, AppCatalog.ExecutablePath(path), AppId: appId,
                                ShellPath: parsing.Length > 0 ? parsing : @"shell:AppsFolder\" + appId,
                                Arguments: Property(item, LinkArguments), SearchAliases: PackageName(appId), ShellIdList: CopyIdList(item));
                    }
                    finally { Marshal.ReleaseComObject(item); }
                    if (entry != null) yield return entry;
                }
            }
            finally { Marshal.ReleaseComObject(items); }
        }
        finally { Marshal.ReleaseComObject(folder); }
    }

    public static AppEntry? Shortcut(string path, AppSource source)
    {
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ShellItemId, out var item) < 0) return null;
        try
        {
            string appId = Property(item, Native.AppUserModelIdKey);
            string arguments = Property(item, LinkArguments);
            string target = Property(item, LinkTarget);
            if (target.Length == 0)
            {
                // Some links expose their target only through IShellLink.
                var link = new ShellLink();
                try
                {
                    ((IPersistFile)link).Load(path, 0);
                    var buffer = new StringBuilder(32768);
                    if (((IShellLinkW)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0) == 0)
                        target = buffer.ToString();
                    if (arguments.Length == 0 && ((IShellLinkW)link).GetArguments(buffer, buffer.Capacity) == 0)
                        arguments = buffer.ToString();
                }
                catch (COMException) { return null; }
                finally { Marshal.ReleaseComObject(link); }
            }
            string executable = AppCatalog.ExecutablePath(target);
            if (executable.Length == 0 && target.Length > 0
                && !target.StartsWith("::", StringComparison.Ordinal) && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return null;
            if (executable.Length == 0 && appId.Length == 0 && target.Length == 0) return null;
            return new(Path.GetFileNameWithoutExtension(path), source, executable, path, appId, Arguments: arguments);
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    public static byte[]? LoadIcon(AppEntry app, int size)
    {
        if (app.Window is { } window)
        {
            string appId = window.WindowAppId.Length > 0 ? window.WindowAppId : window.AppId;
            using var windowIcon = ProductIcons.FromWindow(window)
                ?? (appId.Contains('!') ? ShellIcon(@"shell:AppsFolder\" + appId, size) : null);
            return windowIcon == null ? null : Encode(windowIcon);
        }
        using var bitmap = ShellIcon(app.ShortcutPath, size)
            ?? (app.ShellIdList is { } idList ? ShellIcon(idList, size) : ShellIcon(app.ShellPath, size))
            ?? ShellIcon(app.TargetPath, size);
        if (bitmap != null) return Encode(bitmap);
        if (app.TargetPath.Length == 0) return null;
        using var icon = Icon.ExtractAssociatedIcon(app.TargetPath);
        using var associated = icon?.ToBitmap();
        return associated == null ? null : Encode(associated);
    }

    private static byte[] Encode(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static Bitmap? ShellIcon(string path, int size)
    {
        if (path.Length == 0 || SHCreateItemFromParsingName(path, IntPtr.Zero, ShellItemId, out var item) < 0) return null;
        try { return FactoryIcon(item, size, IconOnly); }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static Bitmap? ShellIcon(byte[] idList, int size)
    {
        if (SHCreateItemFromIDList(idList, ShellItemId, out var item) < 0) return null;
        try { return FactoryIcon(item, size, 0); }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static Bitmap? FactoryIcon(IShellItem item, int size, uint flags)
    {
        if (item is not IShellItemImageFactory factory) return null;
        int result = factory.GetImage(new Size(size, size), flags, out var image);
        if (image == IntPtr.Zero) return null;
        try { return result < 0 ? null : CopyIcon(image); }
        finally { Native.DeleteObject(image); }
    }

    private static byte[]? CopyIdList(IShellItem item)
    {
        if (SHGetIDListFromObject(item, out var idList) < 0) return null;
        try
        {
            // Preserve the AppsFolder identity for lazy icon extraction on a different STA.
            int length = 0;
            int partLength;
            while ((partLength = (ushort)Marshal.ReadInt16(idList, length)) != 0) length += partLength;
            var copy = new byte[length + sizeof(ushort)];
            Marshal.Copy(idList, copy, 0, copy.Length);
            return copy;
        }
        finally { Marshal.FreeCoTaskMem(idList); }
    }

    private static Bitmap CopyIcon(IntPtr image)
    {
        // FromHbitmap alone discards the alpha of Shell icons.
        using var opaque = Image.FromHbitmap(image);
        var header = new BitmapHeader
        {
            Size = Marshal.SizeOf<BitmapHeader>(), Width = opaque.Width, Height = -opaque.Height, Planes = 1, Bits = 32
        };
        byte[] pixels = new byte[opaque.Width * opaque.Height * 4];
        var dc = CreateCompatibleDC(IntPtr.Zero);
        int lines;
        try { lines = GetDIBits(dc, image, 0, opaque.Height, pixels, ref header, 0); }
        finally { if (dc != IntPtr.Zero) DeleteDC(dc); }
        if (lines != opaque.Height || !HasAlpha(pixels)) return new Bitmap(opaque);

        var copy = new Bitmap(opaque.Width, opaque.Height, PixelFormat.Format32bppPArgb);
        try
        {
            var locked = copy.LockBits(new Rectangle(Point.Empty, copy.Size), ImageLockMode.WriteOnly, copy.PixelFormat);
            try { Marshal.Copy(pixels, 0, locked.Scan0, pixels.Length); }
            finally { copy.UnlockBits(locked); }
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }

    private static bool HasAlpha(byte[] pixels)
    {
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) return true;
        return false;
    }

    private static string Name(IShellItem item, uint format) =>
        item.GetDisplayName(format, out var name) == 0 ? name ?? "" : "";

    private static string Property(IShellItem item, Native.PROPERTYKEY key) =>
        item is IShellItem2 properties && properties.GetString(key, out var value) == 0 ? value ?? "" : "";

    private static string PackageName(string appId)
    {
        int separator = appId.IndexOf('!');
        if (separator < 0) return "";
        int publisher = appId.LastIndexOf('_', separator);
        if (publisher < 0) return "";
        return appId[(appId.LastIndexOf('.', publisher) + 1)..publisher];
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, in Guid handler, in Guid iid, out IEnumShellItems items);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2 : IShellItem
    {
        [PreserveSig] new int BindToHandler(IntPtr bindContext, in Guid handler, in Guid iid, out IEnumShellItems items);
        [PreserveSig] new int GetParent(out IShellItem parent);
        [PreserveSig] new int GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] new int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] new int Compare(IShellItem other, uint hint, out int order);
        [PreserveSig] int GetPropertyStore(uint flags, in Guid iid, out IntPtr store);
        [PreserveSig] int GetPropertyStoreWithCreateObject(uint flags, IntPtr createObject, in Guid iid, out IntPtr store);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr keys, uint count, uint flags, in Guid iid, out IntPtr store);
        [PreserveSig] int GetPropertyDescriptionList(in Native.PROPERTYKEY type, in Guid iid, out IntPtr list);
        [PreserveSig] int Update(IntPtr bindContext);
        [PreserveSig] int GetProperty(in Native.PROPERTYKEY key, IntPtr value);
        [PreserveSig] int GetCLSID(in Native.PROPERTYKEY key, out Guid value);
        [PreserveSig] int GetFileTime(in Native.PROPERTYKEY key, out FILETIME value);
        [PreserveSig] int GetInt32(in Native.PROPERTYKEY key, out int value);
        [PreserveSig] int GetString(in Native.PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, uint flags, out IntPtr image);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr idList);
        [PreserveSig] int SetIDList(IntPtr idList);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int count);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int count);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public uint Compression, SizeImage;
        public int XResolution, YResolution;
        public uint Colors, ImportantColors;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderItem(in Guid folder, uint flags, IntPtr token, in Guid iid, out IShellItem item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid iid, out IShellItem item);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out IntPtr idList);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateItemFromIDList([In] byte[] idList, in Guid iid, out IShellItem item);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, int first, int count, [Out] byte[] pixels, ref BitmapHeader info, uint usage);
}
