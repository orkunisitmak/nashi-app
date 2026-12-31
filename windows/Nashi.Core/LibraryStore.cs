using System.Text.Json;
namespace Nashi.Core;

public sealed record LibraryEntry(Guid Id,DateTimeOffset Created,string Action,string[] Paths)
{
    // Computed from Paths: not written to library.json, so saving never probes every file on disk and the file stays half the size.
    [System.Text.Json.Serialization.JsonIgnore]public string Name=>Paths.Length==1?Path.GetFileName(Paths[0]):$"{Paths.Length} files · {Path.GetFileName(Paths[0])}";
    [System.Text.Json.Serialization.JsonIgnore]public string[] AvailablePaths=>Paths.Where(p=>File.Exists(p)||Directory.Exists(p)).ToArray();
}

// Lives outside the portable installation, so replacing the app never replaces
// a user's imported clipboard files, history or appearance preference.
public sealed class LibraryStore
{
    public const int Limit=50;
    public string DirectoryPath{get;}
    public string? RecoveryNotice{get;private set;}
    public IReadOnlyList<LibraryEntry> Entries=>state.Entries;
    public string Appearance=>state.Appearance;
    public bool WindowManagementEnabled=>state.WindowManagementEnabled;
    private State state=new("system",[]);
    // Set when library.json exists but could not be read, or was damaged and could not be copied aside. The next change reads it
    // again first, so it is added to the saved history instead of replacing it.
    private bool unread;
    /// Raised when a change could read the history that was unavailable at startup, so the open window can show it.
    public event Action? Reloaded;
    private string FilePath=>Path.Combine(DirectoryPath,"library.json");
    private sealed record State(string Appearance,List<LibraryEntry> Entries,bool WindowManagementEnabled=true);
    public LibraryStore(string? directory=null)
    {
        DirectoryPath=directory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Nashi");AtomicFile.RecoverOrphan(FilePath,ValidateRecovery,4*1024*1024);
        if(File.Exists(FilePath))Load();
    }
    private void Load()
    {
        try
        {
            if(new FileInfo(FilePath).Length>LimitBytes)throw new InvalidDataException("Library is too large.");
            var loaded=JsonSerializer.Deserialize<State>(AtomicFile.ReadAllText(FilePath))??throw new InvalidDataException("Empty Library.");
            if(loaded.Entries is null||loaded.Entries.Any(e=>e is null||e.Paths is null||e.Paths.Length==0||e.Paths.Length>10000||string.IsNullOrWhiteSpace(e.Action)||e.Paths.Any(p=>string.IsNullOrWhiteSpace(p)||!Path.IsPathFullyQualified(p))))throw new InvalidDataException("Invalid Library entry.");
            state=new(ValidAppearance(loaded.Appearance),loaded.Entries.OrderByDescending(e=>e.Created).Take(Limit).ToList(),loaded.WindowManagementEnabled);
        }
        catch(Exception error)when(error is JsonException or InvalidDataException)
        {
            try{File.Copy(FilePath,FilePath+".recovered-"+Guid.NewGuid().ToString("N"));}catch(Exception backupError)when(backupError is IOException or UnauthorizedAccessException){RecoveryNotice="Library recovery needs access to your Nashi data folder. Your files are safe.";unread=true;return;}
            RecoveryNotice="Your previous Library could not be read. A recovery copy was kept; your files are safe.";
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException)
        {RecoveryNotice="Library is unavailable. Check access to your Nashi data folder.";unread=true;}
    }
    public void Record(string action,IEnumerable<string> paths)
    {
        var existing=paths.Where(p=>File.Exists(p)||Directory.Exists(p)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(existing.Length==0)return;
        Save(state=>state with{Entries=new[]{new LibraryEntry(Guid.NewGuid(),DateTimeOffset.Now,action,existing)}.Concat(state.Entries).Take(Limit).ToList()});
    }
    public void Remove(Guid id)
    {
        if(state.Entries.Any(e=>e.Id==id))Save(state=>state with{Entries=state.Entries.Where(e=>e.Id!=id).ToList()});
    }
    public void Clear()=>Save(state=>state with{Entries=[]});
    public void SetAppearance(string appearance)=>Save(state=>state with{Appearance=ValidAppearance(appearance)});
    public void SetWindowManagement(bool enabled)=>Save(state=>state with{WindowManagementEnabled=enabled});
    // Actions match in English and the app language; file names match the way macOS finds them,
    // ignoring case and accents in the app language ("izmir" finds "İzmir.png", "cafe" finds "Café.pdf").
    public IEnumerable<LibraryEntry> Search(string query,string language="en")
    {
        query=query.Trim();
        return state.Entries.Where(e=>query.Length==0||AppLocalization.Matches(e.Action,query,language)||e.Paths.Any(p=>AppLocalization.Contains(Path.GetFileName(p),query,language)));
    }
    private static string ValidAppearance(string? value)=>value is "light" or "dark"?value:"system";
    private const long LimitBytes=4*1024*1024;
    private static bool ValidateRecovery(string contents)
    {
        var loaded=JsonSerializer.Deserialize<State>(contents)??throw new InvalidDataException("Empty Library.");
        if(loaded.Entries is null||loaded.Entries.Any(e=>e is null||e.Paths is null||e.Paths.Length==0||e.Paths.Length>10000||string.IsNullOrWhiteSpace(e.Action)||e.Paths.Any(p=>string.IsNullOrWhiteSpace(p)||!Path.IsPathFullyQualified(p))))throw new InvalidDataException("Invalid Library entry.");
        ValidAppearance(loaded.Appearance);
        return true;
    }
    private void Save(Func<State,State> change)
    {
        if(unread)
        {
            unread=false;if(File.Exists(FilePath))Load();
            if(unread)throw new IOException(RecoveryNotice);
            Reloaded?.Invoke();
        }
        var next=change(state);
        AtomicFile.WriteAllText(FilePath,JsonSerializer.Serialize(next));state=next;
    }
}
