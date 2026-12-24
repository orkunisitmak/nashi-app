using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Nashi.Core;
using global::Windows.ApplicationModel.DataTransfer;
using global::Windows.Storage;
using Clipboard=System.Windows.Clipboard;
using FileAttributes=System.IO.FileAttributes;
namespace Nashi.Windows;
public static class FileActions
{
    private static readonly Dictionary<IntPtr,ShareSession> shares=[];
    private sealed class ShareSession(DataTransferManager manager)
    {
        internal readonly DataTransferManager Manager=manager;internal string[] Paths=[];
        internal async void Requested(DataTransferManager sender,DataRequestedEventArgs args)
        {
            var paths=Paths.ToArray();var deferral=args.Request.GetDeferral();try{var items=new List<IStorageItem>();foreach(var path in paths)items.Add(Directory.Exists(path)?await StorageFolder.GetFolderFromPathAsync(path):await StorageFile.GetFileFromPathAsync(path));args.Request.Data.Properties.Title=paths.Length==1?Path.GetFileName(paths[0]):$"{paths.Length} files from Nashi";args.Request.Data.SetStorageItems(items);}catch(Exception error){args.Request.FailWithDisplayText(error.Message);}finally{deferral.Complete();}
        }
    }
    public static void Copy(IReadOnlyList<string> paths){var values=new StringCollection();values.AddRange(paths.ToArray());Clipboard.SetFileDropList(values);}
    public static void CopyPaths(IReadOnlyList<string> paths)=>Clipboard.SetText(string.Join(Environment.NewLine,paths));
    internal static ProcessStartInfo BuildTerminalStartInfo(string path,string? windowsTerminalPath=null)
    {
        if(string.IsNullOrWhiteSpace(path)||(!Directory.Exists(path)&&!File.Exists(path)))
            throw new DirectoryNotFoundException("Folder not found.");
        var folder=Directory.Exists(path)?path:Path.GetDirectoryName(path);
        if(string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder))
            throw new DirectoryNotFoundException("Folder not found.");
        var terminal=windowsTerminalPath??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","wt.exe");
        var useWt=File.Exists(terminal);
        var info=new ProcessStartInfo(useWt?terminal:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,WorkingDirectory=folder};
        if(useWt){info.ArgumentList.Add("-d");info.ArgumentList.Add(".");}
        return info;
    }
    public static void Terminal(string path)=>Process.Start(BuildTerminalStartInfo(path))?.Dispose();
    public static async Task<IReadOnlyList<string>> MoveAsync(IReadOnlyList<string> inputs,string destination,IProgress<OperationProgress>? progress,CancellationToken token)
    {
        using var tx=new ExportTransaction(destination);
        var dest=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var toMove=new List<string>();
        var copies=new List<List<Copied>>();
        var staged=new List<string>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in inputs)
        {
            var full=Path.GetFullPath(path);
            if(!File.Exists(full)&&!Directory.Exists(full))throw new FileNotFoundException("Source not found: "+full,full);
            if(Directory.Exists(full)&&(SameDirectory(full,dest)||dest.StartsWith(full.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException("Choose a destination outside the folder being moved.");
            var parent=Path.GetDirectoryName(full);
            if(parent is not null) parent=Path.TrimEndingDirectorySeparator(parent);
            if(parent is not null&&SameDirectory(parent,dest)){resolved[full]=Path.Combine(dest,Path.GetFileName(full));continue;}
            if(!seen.Add(full))continue;
            var target=SafePaths.Unique(tx.StagingDirectory,Path.GetFileName(full));
            var copied=new List<Copied>();await CopyTree(full,target,copied,token);
            staged.Add(target);
            toMove.Add(full);copies.Add(copied);
            progress?.Report(new(staged.Count/(double)inputs.Count*.95,"Preparing move…"));
        }
        token.ThrowIfCancellationRequested();
        if(staged.Count>0)
        {
            var published=tx.Publish(staged,token);
            for(var i=0;i<toMove.Count;i++)resolved[toMove[i]]=published[i];
            // Only after every copy was published may originals be removed. If a
            // locked original remains, the destination is retained and reported.
            var retained=new List<string>();
            for(var i=0;i<toMove.Count;i++)if(!await RemoveCopied(copies[i]))retained.Add(toMove[i]);
            if(retained.Count>0)throw new IOException("Files were copied safely, but some originals could not be removed. New copies are in "+destination+". Check the originals before retrying.");
        }
        return inputs.Select(p=>resolved[Path.GetFullPath(p)]).ToArray();
    }
    // One copied file or folder of a move, with the size and time the file had when it was copied.
    private readonly record struct Copied(string Path,bool Folder,long Length,DateTime Written);
    // Folders are recorded before their contents, so the list read backwards removes contents first.
    private static async Task CopyTree(string source,string target,List<Copied> copied,CancellationToken token,int depth=0)
    {
        token.ThrowIfCancellationRequested();if(depth>64||SafePaths.IsLink(source))throw new InvalidDataException("Move regular files and folders without symbolic links.");
        if(Directory.Exists(source)){Directory.CreateDirectory(target);copied.Add(new(source,true,0,default));foreach(var item in Directory.EnumerateFileSystemEntries(source))await CopyTree(item,SafePaths.ArchiveEntry(target,Path.GetFileName(item)),copied,token,depth+1);}
        else{var info=new FileInfo(source);copied.Add(new(source,false,info.Length,info.LastWriteTimeUtc));await using var input=File.OpenRead(source);await using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);await input.CopyToAsync(output,token);}
    }
    // Removes only what was copied and has not changed since. A file that another program added or changed during
    // the move stays in the source, and so does every folder above it, so nothing is lost that the destination lacks.
    private static async Task<bool> RemoveCopied(List<Copied> copied)
    {
        var complete=true;
        for(var i=copied.Count-1;i>=0;i--)
        {
            var item=copied[i];
            if(item.Folder)
            {
                bool empty;try{if(!Directory.Exists(item.Path))continue;empty=!Directory.EnumerateFileSystemEntries(item.Path).Any();}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){complete=false;continue;}
                if(!empty||!await Retry(()=>Directory.Delete(item.Path,false)))complete=false;
            }
            else
            {
                if(!await RemoveIfUnchanged(item))complete=false;
            }
        }
        return complete;
    }
    // Every attempt checks the file again while holding it open, so no program can write to it between the check and
    // the delete. A program that still has the file open makes the attempt fail, and the next attempt sees any change it
    // made in the meantime. A changed or read-only file is kept at once, because retrying would not change that.
    private static async Task<bool> RemoveIfUnchanged(Copied item)
    {
        for(var attempt=0;;attempt++)
        {
            try
            {
                using(new FileStream(item.Path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                {
                    var info=new FileInfo(item.Path);
                    if(info.Length!=item.Length||info.LastWriteTimeUtc!=item.Written||info.IsReadOnly)return false;
                    File.Delete(item.Path);
                }
                return true;
            }
            catch(Exception ex)when(ex is FileNotFoundException or DirectoryNotFoundException){return true;}
            catch(Exception ex)when(attempt<4&&(ex is IOException or UnauthorizedAccessException)){await Task.Delay(25*(attempt+1),CancellationToken.None);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
        }
    }
    // A folder can stay locked for a moment (antivirus, indexing, sync): retry a few times.
    private static async Task<bool> Retry(Action remove)
    {
        for(var attempt=0;;attempt++)
        {
            try{remove();return true;}
            catch(DirectoryNotFoundException){return true;}
            catch(Exception ex)when(attempt<4&&(ex is IOException or UnauthorizedAccessException)){await Task.Delay(25*(attempt+1),CancellationToken.None);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
        }
    }
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Auto)]private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string lpFileName,uint dwDesiredAccess,uint dwShareMode,IntPtr lpSecurityAttributes,uint dwCreationDisposition,uint dwFlagsAndAttributes,IntPtr hTemplateFile);
    [StructLayout(LayoutKind.Sequential)]internal struct BY_HANDLE_FILE_INFORMATION{public uint dwFileAttributes;public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime,ftLastAccessTime,ftLastWriteTime;public uint dwVolumeSerialNumber,nFileSizeHigh,nFileSizeLow,nNumberOfLinks,nFileIndexHigh,nFileIndexLow;}
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile,out BY_HANDLE_FILE_INFORMATION lpFileInformation);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Auto)]private static extern uint GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile,[Out]System.Text.StringBuilder lpszFilePath,uint cchFilePath,uint dwFlags);
    private static string? GetFinalPath(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        var sb=new System.Text.StringBuilder(1024);
        var len=GetFinalPathNameByHandle(handle,sb,(uint)sb.Capacity,0);
        if(len>=sb.Capacity)
        {
            sb.EnsureCapacity((int)len+1);
            len=GetFinalPathNameByHandle(handle,sb,(uint)sb.Capacity,0);
        }
        return(len>0&&len<sb.Capacity)?sb.ToString(0,(int)len):null;
    }
    internal static bool CompareDirectoryIdentity(bool infoOkA,in BY_HANDLE_FILE_INFORMATION infoA,bool infoOkB,in BY_HANDLE_FILE_INFORMATION infoB,Func<string?> getFinalA,Func<string?> getFinalB)
    {
        if(infoOkA&&infoOkB)
        {
            if(infoA.dwVolumeSerialNumber!=infoB.dwVolumeSerialNumber)
                return false;
            var hasIdA=infoA.nFileIndexHigh!=0||infoA.nFileIndexLow!=0;
            var hasIdB=infoB.nFileIndexHigh!=0||infoB.nFileIndexLow!=0;
            if(hasIdA&&hasIdB)
                return infoA.nFileIndexHigh==infoB.nFileIndexHigh&&infoA.nFileIndexLow==infoB.nFileIndexLow;
        }
        var finalA=getFinalA();
        var finalB=getFinalB();
        if(finalA is not null&&finalB is not null)
            return string.Equals(finalA,finalB,StringComparison.OrdinalIgnoreCase);
        throw new IOException("Could not determine physical directory identity.");
    }
    internal static bool SameDirectory(string a,string b)
    {
        var normA=Path.TrimEndingDirectorySeparator(Path.GetFullPath(a));
        var normB=Path.TrimEndingDirectorySeparator(Path.GetFullPath(b));
        if(string.Equals(normA,normB,StringComparison.OrdinalIgnoreCase))return true;
        try
        {
            using var hA=CreateFile(normA,0x0080,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
            var errA=hA.IsInvalid?Marshal.GetLastWin32Error():0;
            using var hB=CreateFile(normB,0x0080,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
            var errB=hB.IsInvalid?Marshal.GetLastWin32Error():0;
            if(hA.IsInvalid)
            {
                if(errA is not (2 or 3))
                    throw new IOException($"Cannot access directory '{normA}' to verify identity (Win32 error {errA}).");
                if(hB.IsInvalid&&errB is not (0 or 2 or 3))
                    throw new IOException($"Cannot access directory '{normB}' to verify identity (Win32 error {errB}).");
                return false;
            }
            if(hB.IsInvalid)
            {
                if(errB is not (2 or 3))
                    throw new IOException($"Cannot access directory '{normB}' to verify identity (Win32 error {errB}).");
                return false;
            }

            var infoOkA=GetFileInformationByHandle(hA,out var infoA);
            var infoOkB=GetFileInformationByHandle(hB,out var infoB);
            if(infoOkA&&(infoA.dwFileAttributes&0x10)==0||infoOkB&&(infoB.dwFileAttributes&0x10)==0)
                return false;

            return CompareDirectoryIdentity(infoOkA,in infoA,infoOkB,in infoB,()=>GetFinalPath(hA),()=>GetFinalPath(hB));
        }
        catch(Exception ex) when(ex is not IOException)
        {
            throw new IOException($"Error verifying directory identity for '{normA}' and '{normB}': {ex.Message}",ex);
        }
    }
    [ComImport,Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]private interface IShareInterop{IntPtr GetForWindow(IntPtr window,ref Guid id);void ShowShareUIForWindow(IntPtr window);}
    public static void Share(Window owner,IReadOnlyList<string> paths)
    {
        var handle=new WindowInteropHelper(owner).Handle;var interop=DataTransferManager.As<IShareInterop>();
        if(!shares.TryGetValue(handle,out var session))
        {
            var id=new Guid("a5caee9b-8708-49d1-8d36-67d25a8da00c");var pointer=interop.GetForWindow(handle,ref id);DataTransferManager manager;try{manager=WinRT.MarshalInterface<DataTransferManager>.FromAbi(pointer);}finally{Marshal.Release(pointer);}
            session=new(manager);manager.DataRequested+=session.Requested;shares[handle]=session;var retained=session;owner.Closed+=(_,_)=>{retained.Manager.DataRequested-=retained.Requested;shares.Remove(handle);};
        }
        session.Paths=paths.ToArray();
        interop.ShowShareUIForWindow(handle);
    }
}
