using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Y2Kstation {
// Windows Common Item Dialog only. No custom browser or legacy fallback.
public static class FolderPicker {
 const int Cancelled=unchecked((int)0x800704C7);
 const uint FOS_PICKFOLDERS=0x20, FOS_FORCEFILESYSTEM=0x40, FOS_PATHMUSTEXIST=0x800, FOS_NOCHANGEDIR=0x8;
 public static string Show(Window owner,string title,string initialFolder=null){return Pick(owner,title,initialFolder,true);}
 public static string ShowEmulator(Window owner){return Pick(owner,"Choose an emulator or its shortcut",Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),false);}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct FilterSpec {[MarshalAs(UnmanagedType.LPWStr)]public string Name;[MarshalAs(UnmanagedType.LPWStr)]public string Pattern;}
 static string Pick(Window owner,string title,string initialFolder,bool folder){
  IFileOpenDialog dialog=null;IShellItem initial=null,result=null;IntPtr path=IntPtr.Zero;
  try {
   dialog=(IFileOpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
   uint options;dialog.GetOptions(out options);dialog.SetOptions(options|(folder?FOS_PICKFOLDERS:0x1000u|0x100000u)|FOS_FORCEFILESYSTEM|FOS_PATHMUSTEXIST|FOS_NOCHANGEDIR);
   if(!folder)dialog.SetFileTypes(3,new[]{new FilterSpec{Name="Emulators and shortcuts",Pattern="*.exe;*.lnk"},new FilterSpec{Name="Emulator applications",Pattern="*.exe"},new FilterSpec{Name="Shortcuts",Pattern="*.lnk"}});
   dialog.SetTitle(title);
   if(!String.IsNullOrWhiteSpace(initialFolder)){
    if(File.Exists(initialFolder))initialFolder=Path.GetDirectoryName(initialFolder);
    if(Directory.Exists(initialFolder)){Guid iid=typeof(IShellItem).GUID;int hr=SHCreateItemFromParsingName(Path.GetFullPath(initialFolder),IntPtr.Zero,ref iid,out initial);if(hr>=0)dialog.SetFolder(initial);}
   }
   int status=dialog.Show(owner==null?IntPtr.Zero:new WindowInteropHelper(owner).EnsureHandle());
   if(status==Cancelled)return null;Marshal.ThrowExceptionForHR(status);
   dialog.GetResult(out result);result.GetDisplayName(0x80058000,out path); // SIGDN_FILESYSPATH
   string selected=Marshal.PtrToStringUni(path);
   if(folder?!Directory.Exists(selected):!File.Exists(selected))throw new IOException("The selection is no longer available.");
   return selected;
  }finally{
   if(path!=IntPtr.Zero)Marshal.FreeCoTaskMem(path);
   if(result!=null)Marshal.FinalReleaseComObject(result);
   if(initial!=null)Marshal.FinalReleaseComObject(initial);
   if(dialog!=null)Marshal.FinalReleaseComObject(dialog);
  }
 }
 [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=true)]
 static extern int SHCreateItemFromParsingName(string path,IntPtr binding,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IShellItem item);
 [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IShellItem {
  void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IntPtr result);
  void GetParent(out IShellItem parent);
  void GetDisplayName(uint kind,out IntPtr name);
  void GetAttributes(uint mask,out uint attributes);
  void Compare(IShellItem other,uint hint,out int order);
 }
 // Includes inherited IModalWindow/IFileDialog methods in native vtable order.
 [ComImport,Guid("D57C7288-D4AD-4768-BE02-9D969532D960"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IFileOpenDialog {
  [PreserveSig]int Show(IntPtr owner);
  void SetFileTypes(uint count,[MarshalAs(UnmanagedType.LPArray,SizeParamIndex=0)]FilterSpec[] filters);
  void SetFileTypeIndex(uint index);
  void GetFileTypeIndex(out uint index);
  void Advise(IntPtr events,out uint cookie);
  void Unadvise(uint cookie);
  void SetOptions(uint options);
  void GetOptions(out uint options);
  void SetDefaultFolder(IShellItem folder);
  void SetFolder(IShellItem folder);
  void GetFolder(out IShellItem folder);
  void GetCurrentSelection(out IShellItem item);
  void SetFileName([MarshalAs(UnmanagedType.LPWStr)]string name);
  void GetFileName(out IntPtr name);
  void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
  void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string text);
  void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
  void GetResult(out IShellItem item);
  void AddPlace(IShellItem item,uint alignment);
  void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)]string extension);
  void Close(int result);
  void SetClientGuid(ref Guid guid);
  void ClearClientData();
  void SetFilter(IntPtr filter);
  void GetResults(out IntPtr items);
  void GetSelectedItems(out IntPtr items);
 }
}
}
