using System.Text.Json;
namespace Nashi.Core;
public sealed record OutputProfile(double Quality=.85,bool PreserveMetadata=true,int AudioBitrate=256,string SampleDepth="matchSource",int MaxVideoHeight=0,int GifFrameRate=15,int GifWidth=960,string Compression="balanced",string Layout="editable",string EpubLayout="reflowable",int Dpi=144);
public sealed record Preferences
{
    public string Language{get;init;}="en";
    public bool AutomaticUpdateChecks{get;init;}=true;
    public bool Enabled{get;init;}=true;public string ShortcutExcludedApps{get;init;}="";public bool Feedback{get;init;}=true;public bool Animations{get;init;}=true;public bool KeepInTray{get;init;}=true;public bool RevealFinished{get;init;}
    public bool ToolsPromptSeen{get;init;}
    /// H.264 video exports use NVENC or Quick Sync when FFmpeg can open one, and libx264 when not.
    public bool HardwareVideoEncoding{get;init;}=true;
    public double WheelScale{get;init;}=1;public string WheelFinish{get;init;}="glass";public string FloatBehavior{get;init;}="createNew";
    public string ToolsModifier{get;init;}="Ctrl";public string ConvertModifier{get;init;}="Shift";public string ActionsModifier{get;init;}="Alt";
    public string OutputMode{get;init;}="beside";public string OutputFolder{get;init;}="";public string DownloadFolder{get;init;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    public Dictionary<string,OutputProfile> Formats{get;init;}=[];
    public string[] HiddenWheelFormats{get;init;}=[];public string[] HiddenWheelTools{get;init;}=[];public string[] HiddenWheelActions{get;init;}=[];
}
/// Names the modifier chord held during a drag and maps it to the wheel it opens.
public static class DragChord
{
    /// The held chord as "Ctrl", "Ctrl+Shift", "Ctrl+Shift+Alt"... in the order Settings uses; empty when no modifier is held.
    public static string Name(bool ctrl,bool shift,bool alt)=>string.Join('+',new[]{ctrl?"Ctrl":null,shift?"Shift":null,alt?"Alt":null}.OfType<string>());
    /// The wheel a held chord opens, or null. Only the exact chord chosen in Settings opens a wheel, so Ctrl+Shift
    /// never falls back to the Ctrl wheel while Tools is set to Ctrl.
    public static string? Wheel(string chord,Preferences p)=>chord==p.ToolsModifier?"tools":chord==p.ConvertModifier?"convert":chord==p.ActionsModifier?"actions":null;
}
public static class WheelDrop
{
    /// The tool a drop on the global wheel runs, or null. A link hint that settles only at the drop can rebuild the
    /// choices (an image link turning into video downloads); the drop then runs nothing instead of a tool the user never saw.
    public static string? Accepted(IEnumerable<string> shown,IEnumerable<string> dropped,string selection)=>selection.Length>0&&shown.SequenceEqual(dropped)?selection:null;
}
public sealed class PreferencesStore
{
    private readonly string file;public Preferences Value{get;private set;}=new();public string? RecoveryNotice{get;private set;}
    // Set when the settings file exists but could not be read (often a brief antivirus or OneDrive lock at startup).
    // The first save then keeps a copy of that file instead of silently replacing the user's settings with defaults.
    private bool keepUnreadFile;
    public PreferencesStore(string directory)
    {
        file=Path.Combine(directory,"preferences.json");AtomicFile.RecoverOrphan(file,ValidateRecovered,1_000_000);
        if(!File.Exists(file))return;
        try
        {
            if(new FileInfo(file).Length>1_000_000)throw new InvalidDataException("Preferences are too large.");
            Value=JsonSerializer.Deserialize<Preferences>(AtomicFile.ReadAllText(file))??throw new InvalidDataException("Preferences are empty.");
            Value=Value with{Language=AppLocalization.Normalize(Value.Language),HiddenWheelFormats=Value.HiddenWheelFormats??[],HiddenWheelTools=Value.HiddenWheelTools??[],HiddenWheelActions=Value.HiddenWheelActions??[]};Validate(Value);
        }
        catch(Exception error)when(error is JsonException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            var quarantine=file+".recovered-"+Guid.NewGuid().ToString("N");
            try
            {
                File.Move(file,quarantine);
            }
            catch(Exception backupError)when(backupError is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                RecoveryNotice="Settings recovery needs access to your Nashi data folder. Defaults are in use.";Value=new();return;
            }
            RecoveryNotice="Settings could not be loaded. Defaults are in use; a recovery copy was kept.";Value=new();
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){RecoveryNotice="Settings are unavailable. Check access to your Nashi data folder.";Value=new();keepUnreadFile=true;}
    }
    private static bool ValidateRecovered(string contents)
    {
        var value=JsonSerializer.Deserialize<Preferences>(contents)??throw new InvalidDataException("Preferences are empty.");
        Validate(value with{Language=AppLocalization.Normalize(value.Language),HiddenWheelFormats=value.HiddenWheelFormats??[],HiddenWheelTools=value.HiddenWheelTools??[],HiddenWheelActions=value.HiddenWheelActions??[]});
        return true;
    }
    private static void Validate(Preferences p)
    {
        if(p.ShortcutExcludedApps is null||p.ShortcutExcludedApps.Length>512||p.ShortcutExcludedApps.Split(',').Length>20)throw new ArgumentException("Choose up to 20 excluded application names.");
        if(p.Language is not ("en" or "tr")||p.Formats is null||p.Formats.Count>100||p.Formats.Any(pair=>pair.Value is null)||p.WheelFinish is not ("glass" or "solid")||p.FloatBehavior is not ("createNew" or "addToExisting")||p.OutputFolder is null||p.DownloadFolder is null)throw new ArgumentException("Invalid preferences.");
        var shortcuts=new[]{p.ToolsModifier,p.ConvertModifier,p.ActionsModifier};if(shortcuts.Distinct().Count()!=3||shortcuts.Any(s=>!new[]{"Ctrl","Shift","Alt","Ctrl+Shift","Ctrl+Alt","Shift+Alt"}.Contains(s))||!double.IsFinite(p.WheelScale)||p.WheelScale<.85||p.WheelScale>1.4||p.OutputMode is not ("beside" or "ask" or "folder"))throw new ArgumentException("Choose distinct drag shortcuts and valid output settings.");
        if(new[]{p.HiddenWheelFormats,p.HiddenWheelTools,p.HiddenWheelActions}.Any(ids=>ids is null||ids.Length>200||ids.Any(id=>id is null||id.Length>64)))throw new ArgumentException("Invalid preferences.");
        foreach(var profile in p.Formats.Values)if(!double.IsFinite(profile.Quality)||profile.Quality<.1||profile.Quality>1||profile.AudioBitrate<8||profile.AudioBitrate>512||profile.Dpi<36||profile.Dpi>600||profile.GifFrameRate<1||profile.GifFrameRate>60||profile.GifWidth<16||profile.GifWidth>8192||profile.MaxVideoHeight<0||profile.MaxVideoHeight>8192||profile.SampleDepth is not ("matchSource" or "pcm16" or "pcm24" or "pcm32" or "float32")||profile.Layout is not ("editable" or "preserve")||profile.EpubLayout is not ("reflowable" or "fixed"))throw new ArgumentException("Choose supported export defaults.");
    }
    public void Save(Preferences value)
    {
        Validate(value);
        if(keepUnreadFile)
        {
            // Without a copy the save would replace settings that were never read, so it waits until the file is free.
            try{if(File.Exists(file))File.Copy(file,file+".recovered-"+Guid.NewGuid().ToString("N"));}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){throw new IOException("Settings are still in use by another program. Try again in a moment.",error);}
            keepUnreadFile=false;
        }
        AtomicFile.WriteAllText(file,JsonSerializer.Serialize(value));Value=value;
    }
    public OutputProfile Profile(string format)=>Value.Formats.GetValueOrDefault(format,new());
    public void SetProfile(string format,OutputProfile profile){var formats=new Dictionary<string,OutputProfile>(Value.Formats){[format]=profile};Save(Value with{Formats=formats});}
}
