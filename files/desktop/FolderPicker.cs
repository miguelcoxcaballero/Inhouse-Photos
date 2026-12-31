using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace InhousePhotos {
  // Use the Windows folder picker with its address bar, pinned locations and
  // drives. The shell dialog neither changes the working directory nor adds
  // the selected private folder to the user's recent documents.
  internal static class FolderPicker {
    const uint PickFolders=0x20, ForceFileSystem=0x40, PathMustExist=0x800, NoChangeDirectory=0x8, DontAddToRecent=0x02000000;
    const int Cancelled=unchecked((int)0x800704C7);
    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    class FileOpenDialog {}

    // IFileDialog methods, in vtable order through GetResult.
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
    interface IFileDialog {
      [PreserveSig] int Show(IntPtr parent);
      void SetFileTypes(uint count,IntPtr filters);
      void SetFileTypeIndex(uint index);
      void GetFileTypeIndex(out uint index);
      void Advise(IntPtr handler,out uint cookie);
      void Unadvise(uint cookie);
      void SetOptions(uint options);
      void GetOptions(out uint options);
      void SetDefaultFolder(IntPtr folder);
      void SetFolder(IntPtr folder);
      void GetFolder(out IntPtr folder);
      void GetCurrentSelection(out IntPtr item);
      void SetFileName([MarshalAs(UnmanagedType.LPWStr)]string name);
      void GetFileName(out IntPtr name);
      void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
      void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string text);
      void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)]string text);
      void GetResult([MarshalAs(UnmanagedType.Interface)]out IShellItem result);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    interface IShellItem {
      void BindToHandler(IntPtr bindContext,ref Guid handler,ref Guid iid,out IntPtr result);
      void GetParent(out IntPtr parent);
      void GetDisplayName(uint type,[MarshalAs(UnmanagedType.LPWStr)]out string name);
    }

    internal static string Choose(Window owner,string title,bool allowCreate=true) {
      IFileDialog dialog=null;
      IShellItem folder=null;
      try {
        dialog=(IFileDialog)new FileOpenDialog();
        uint options;
        dialog.GetOptions(out options);
        dialog.SetOptions(options|PickFolders|ForceFileSystem|PathMustExist|NoChangeDirectory|DontAddToRecent);
        dialog.SetTitle(title);dialog.SetOkButtonLabel("Elegir esta carpeta");
        int code=dialog.Show(new WindowInteropHelper(owner).Handle);
        if(code==Cancelled)return null;
        Marshal.ThrowExceptionForHR(code);
        dialog.GetResult(out folder);
        string path;
        folder.GetDisplayName(0x80058000,out path); // SIGDN_FILESYSPATH
        return path;
      } catch(COMException) {
        using(var fallback=new System.Windows.Forms.FolderBrowserDialog{Description=title,ShowNewFolderButton=allowCreate})
          return fallback.ShowDialog()==System.Windows.Forms.DialogResult.OK?fallback.SelectedPath:null;
      } finally {
        if(folder!=null)Marshal.ReleaseComObject(folder);
        if(dialog!=null)Marshal.ReleaseComObject(dialog);
      }
    }
  }
}
