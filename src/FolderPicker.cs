using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Выбор папки обычным окном Проводника (адресная строка, быстрый доступ, поиск), а не старым деревом папок
    static class FolderPicker
    {
        // Порядок методов — как в заголовке Windows SDK (ShObjIdl_core.h): именно по нему вызов попадает в нужную функцию
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem item);
            void GetDisplayName(uint kind, out IntPtr name);
        }

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialog { }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        const uint PickFolders = 0x20, OnlyFiles = 0x40, MustExist = 0x800, FilePath = 0x80058000;   // FOS_PICKFOLDERS, FOS_FORCEFILESYSTEM, FOS_PATHMUSTEXIST, SIGDN_FILESYSPATH
        const int Cancelled = unchecked((int)0x800704C7);                                             // ERROR_CANCELLED

        // Папка, которую выбрал человек; null — передумал. from — откуда начать (если такой папки нет — ближайшая над ней)
        public static string Pick(IWin32Window owner, string title, string from)
        {
            while (!string.IsNullOrEmpty(from) && !Directory.Exists(from)) from = Path.GetDirectoryName(from);
            IFileDialog d = null;
            try
            {
                d = Open(title, from);
                int hr = d.Show(owner == null ? IntPtr.Zero : owner.Handle);
                if (hr == Cancelled) return null;
                if (hr == 0) { IShellItem item; d.GetResult(out item); return PathOf(item); }
            }
            catch { }
            finally { if (d != null) Marshal.ReleaseComObject(d); }
            // новое окно не открылось — остаётся старое
            using (var fb = new FolderBrowserDialog { Description = title, SelectedPath = from ?? "" })
                return fb.ShowDialog(owner) == DialogResult.OK ? fb.SelectedPath : null;
        }

        static IFileDialog Open(string title, string from)
        {
            var d = (IFileDialog)new FileOpenDialog();
            uint options;
            d.GetOptions(out options);
            d.SetOptions(options | PickFolders | OnlyFiles | MustExist);
            d.SetTitle(title);
            if (!string.IsNullOrEmpty(from))
            {
                IShellItem item;
                Guid iid = typeof(IShellItem).GUID;
                SHCreateItemFromParsingName(from, IntPtr.Zero, ref iid, out item);
                d.SetFolder(item);
            }
            return d;
        }

        static string PathOf(IShellItem item)
        {
            IntPtr p;
            item.GetDisplayName(FilePath, out p);
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }

        // Для самопроверки: окно готово к показу и откроется в папке from. Само окно не показываем
        public static string Ready(string from)
        {
            var d = Open("test", from);
            try
            {
                uint options;
                IShellItem at;
                d.GetOptions(out options);
                d.GetFolder(out at);
                return (options & PickFolders) != 0 ? PathOf(at) : null;
            }
            finally { Marshal.ReleaseComObject(d); }
        }
    }
}
