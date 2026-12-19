using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Nashi.Core;
public sealed class MetadataService(string root,string? perlSearchPath=null)
{
    public static readonly string[] EditableTags=["EXIF:Artist","EXIF:Copyright","EXIF:ImageDescription","EXIF:Make","EXIF:Model","EXIF:Software","EXIF:DateTimeOriginal","EXIF:CreateDate","EXIF:ModifyDate","EXIF:UserComment","XMP:Title","XMP:Description","XMP:Creator","XMP:Rights","PDF:Title","PDF:Author","PDF:Subject","PDF:Keywords","QuickTime:Title","QuickTime:Artist","QuickTime:Comment","ID3:Title","ID3:Artist","ID3:Album","ID3:Year","ID3:Genre","ID3:Comment"];
    // Windows gets ExifTool with Strawberry Perl; Linux gets the plain Perl script and needs a system perl.
    private static readonly string FileName=OperatingSystem.IsWindows()?"exiftool.exe":"exiftool";
    // The exiftool script starts with "#!/usr/bin/env perl" and loads lib/Image/ExifTool.pm beside itself.
    private bool Ready(string directory)=>File.Exists(Path.Combine(directory,FileName))&&ToolInstallation.CanExecute(Path.Combine(directory,FileName))&&(OperatingSystem.IsWindows()||File.Exists(Path.Combine(directory,"lib","Image","ExifTool.pm"))&&PerlUsable());
    private bool PerlUsable()
    {
        foreach(var entry in (perlSearchPath??Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            if(!Path.IsPathFullyQualified(entry))continue;var perl=Path.Combine(entry,"perl");
            // perl is often a symlink (perl -> perl5.x), so usability is checked on its target like Toolchain does.
            try{var checkedPath=new FileInfo(perl).ResolveLinkTarget(true) is FileInfo target?target.FullName:perl;if(ToolInstallation.UsableFile(checkedPath)&&ToolInstallation.CanExecute(checkedPath))return true;}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return false;
    }
    // SourceForge keeps only the ten newest releases, so the Windows archive of a pinned version disappears after a
    // few months. An earlier verified install keeps working and is not downloaded again.
    private const string Version="13.69";
    private static readonly string[] InstalledVersions=[Version,"13.59"];
    public string? Executable=>InstalledVersions.Select(version=>Path.Combine(root,"metadata-"+version)).Where(Ready).Select(directory=>Path.Combine(directory,FileName)).FirstOrDefault();
    public async Task InstallAsync(IProgress<OperationProgress>? progress,CancellationToken token)
    {
        if(Executable is not null)return;var windows=OperatingSystem.IsWindows();
        if(!windows&&!PerlUsable())throw new InvalidOperationException("ExifTool needs Perl. Install perl and try again.");
        // The Windows package (ExifTool with Strawberry Perl) is published only on SourceForge. Linux takes the same
        // release from ExifTool's GitHub repository at its tagged commit, an address that does not expire.
        var (url,sha256,script)=windows?("https://downloads.sourceforge.net/project/exiftool/exiftool-"+Version+"_64.zip","76a88a7bc13b0235b2d01f633cfb7964536ea9fe0dbafc2382a382b7d52d1c04","exiftool(-k).exe"):("https://codeload.github.com/exiftool/exiftool/tar.gz/1d9781837a899e285f3ee4a44929e0bfda5d1abf","7fbb7d0a2b12ce9a582c16a0c5b45faee3dcb468e29a3a7bdb10664ac430f274","exiftool");
        Directory.CreateDirectory(root);var stage=Path.Combine(root,".metadata-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
        try
        {
            var zip=Path.Combine(stage,windows?"exiftool.zip":"exiftool.tar.gz");await VerifiedDownload.FetchAsync(new(url),zip,30_000_000,p=>progress?.Report(new(p*.8,"Downloading ExifTool…")),token);
            await using(var file=File.OpenRead(zip))if(Convert.ToHexString(await SHA256.HashDataAsync(file,token)).ToLowerInvariant()!=sha256)throw new InvalidDataException("Metadata tools checksum mismatch.");
            var unpack=ArchiveEngine.Extract(zip,stage,null,null,token)[0];var exe=Directory.GetFiles(unpack,script,SearchOption.AllDirectories).Single();var folder=Path.GetDirectoryName(exe)!;if(windows)File.Move(exe,Path.Combine(folder,"exiftool.exe"));ToolInstallation.MakeExecutable(Path.Combine(folder,FileName));token.ThrowIfCancellationRequested();ToolInstallation.Publish(folder,Path.Combine(root,"metadata-"+Version),Ready);progress?.Report(new(1,"Metadata tools ready"));
        }finally{AtomicFile.TryDeleteDirectory(stage);}
    }
    public async Task<IReadOnlyDictionary<string,string>> ReadAsync(string input,CancellationToken token=default)
    {
        var exe=Executable??throw new InvalidOperationException("Set up metadata tools once.");var result=await RunExifToolAsync(exe,["-json","-G","-s","-charset","filename=UTF8","--",Path.GetFullPath(input)],token);using var json=JsonDocument.Parse(result.Output);return json.RootElement[0].EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.ToString());
    }
    public async Task CopyImageTagsAsync(string source,string output,CancellationToken token)
    {
        // Pixels are already oriented and converted to sRGB. Do not reattach a
        // stale orientation, source ICC profile, preview or image dimensions.
        // "#=" writes the number. A plain "=1" is matched against ExifTool's names and
        // resolves to "Rotate 180", the only one containing a 1.
        var exe=Executable??throw new InvalidOperationException("Metadata tools are not ready.");await RunExifToolAsync(exe,["-overwrite_original","-charset","filename=UTF8","-tagsFromFile",Path.GetFullPath(source),"-all:all","--ICC_Profile","--Orientation","--ThumbnailImage","--PreviewImage","--JpgFromRaw","--ImageWidth","--ImageHeight","--ExifImageWidth","--ExifImageHeight","-Orientation#=1","-ColorSpace=sRGB","--",Path.GetFullPath(output)],token);
    }
    public async Task<IReadOnlyList<string>> WriteAsync(IReadOnlyList<string> inputs,string destination,bool removeAll,IReadOnlyDictionary<string,string>? updates=null,IReadOnlyList<string>? removals=null,IProgress<OperationProgress>? progress=null,CancellationToken token=default)
    {
        if(updates?.Keys.Any(k=>!EditableTags.Contains(k))==true||removals?.Any(k=>!EditableTags.Contains(k))==true)throw new ArgumentException("Choose one of the editable metadata fields.");
        using var tx=new ExportTransaction(destination);var outputs=new List<string>();
        foreach(var input in inputs)
        {
            token.ThrowIfCancellationRequested();var output=SafePaths.Unique(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+" Metadata"+Path.GetExtension(input));
            if(FeatureCatalog.Extension(input)=="pdf"&&removeAll){var fresh=DocumentEngine.Pdf("removeMetadata",[input],tx.StagingDirectory,token:token)[0];File.Move(fresh,output);}else{File.Copy(input,output);File.SetAttributes(output,File.GetAttributes(output)&~FileAttributes.ReadOnly);}
            var ext=FeatureCatalog.Extension(input);
            var args=new List<string>{"-overwrite_original","-P","-charset","filename=UTF8"};
            if(removeAll)
            {
                args.Add("-all=");
                if(ext=="tiff")
                {
                    args.Add("-CommonIFD0=");
                    var raw=await ReadAsync(input,token);
                    foreach(var name in new[]{"DocumentName","HostComputer","ImageID"})
                        if(raw.Keys.Any(k=>k.EndsWith(":"+name,StringComparison.OrdinalIgnoreCase)))args.Add("-IFD0:"+name+"=");
                }
                if(FeatureCatalog.IsImage(input)||ext=="gif")args.AddRange(["-tagsfromfile","@","-Orientation","-ICC_Profile","-ColorSpaceTags"]);
            }
            if(removals is not null)args.AddRange(removals.Select(k=>"-"+k+"="));
            if(updates is not null)
            {
                var needsE = updates.Values.Any(v => v.Contains('\n') || v.Contains('\r') || v.StartsWith(' '));
                if (needsE)
                {
                    args.Add("-E");
                    foreach (var (k, v) in updates)
                    {
                        var val = v.Replace("&", "&amp;").Replace("\r", "&#13;").Replace("\n", "&#10;");
                        if (val.StartsWith(' '))
                        {
                            val = "&#32;" + val[1..];
                        }
                        args.Add("-" + k + "=" + val);
                    }
                }
                else
                {
                    args.AddRange(updates.Select(p => "-" + p.Key + "=" + p.Value));
                }
            }
            args.AddRange(["--",output]);
            var exe=Executable??throw new InvalidOperationException("Set up metadata tools once.");await RunExifToolAsync(exe,args,token);outputs.Add(output);progress?.Report(new(outputs.Count/(double)inputs.Count*.98,"Saving metadata…"));
        }
        return tx.Publish(outputs,token);
    }

    private async Task<ProcessResult> RunExifToolAsync(string exe, IReadOnlyList<string> args, CancellationToken token)
    {
        // Empty -config must be the first CLI argument to disable loading any user ~/.ExifTool_config Perl script.
        if (!OperatingSystem.IsWindows())
        {
            return await ProcessRunner.RunAsync(exe, ["-config", "", .. args], token);
        }

        var input = string.Join("\n", args);
        return await ProcessRunner.RunAsync(exe, ["-config", "", "-charset", "filename=UTF8", "-@", "-"], token, standardInput: input);
    }
}
