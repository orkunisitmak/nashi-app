using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Nashi.Core;
namespace Nashi.Windows;

/// Reads only the three configured modifiers and primary mouse button. It never
/// records keystrokes or polls the clipboard. Actual files/links arrive through
/// OLE drag/drop after the user chooses a wheel segment.
public sealed class GlobalDragController:IDisposable
{
    [StructLayout(LayoutKind.Sequential)]internal struct NativePoint{public int X,Y;}
    [DllImport("user32.dll")]private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]private static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]private static extern bool UnregisterHotKey(IntPtr window,int id);
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct GuiThreadInfo{public int Size,Flags;public IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;public NativeRect CaretRect;}
    [DllImport("user32.dll")]private static extern bool GetGUIThreadInfo(uint thread,ref GuiThreadInfo info);
    /// True while the foreground thread is in a window move/size loop (title-bar drag).
    /// Those drags belong to window management and never carry files.
    private static bool InMoveSize(){var info=new GuiThreadInfo{Size=Marshal.SizeOf<GuiThreadInfo>()};return GetGUIThreadInfo(0,ref info)&&(info.Flags&0x2)!=0;}
    [DllImport("oleacc.dll")]private static extern int AccessibleObjectFromPoint(NativePoint point,[MarshalAs(UnmanagedType.Interface)]out object accessible,[MarshalAs(UnmanagedType.Struct)]out object child);
    private readonly Window owner;private readonly PreferencesStore preferences;private readonly Action<string,IDataObject,string?> dropped;private readonly Action link;private readonly System.Windows.Threading.DispatcherTimer timer;
    private NativePoint start;private bool down,opened;private Task<string?>? hint;private GlobalDropWheel? wheel,dismissingWheel;private HwndSource? source;private IntPtr handle;private bool? shortcutEnabled;private System.Windows.Threading.DispatcherTimer? dismiss;
    private void ClosePendingWheel(){dismiss?.Stop();dismiss=null;if(dismissingWheel is {IsVisible:true} stale)stale.Close();dismissingWheel=null;}
    private readonly ForegroundAppIdentity foregroundIdentity=new();
    private readonly HotkeyRegistrationRetry hotkeyRetry=new();
    internal GlobalDropWheel? ActiveWheel=>wheel;
    public bool LinkShortcutRegistered{get;private set;}
    private bool OwnerAvailable=>DesktopGeometry.IsInteractive(owner);
    public GlobalDragController(Window owner,PreferencesStore preferences,Action<string,IDataObject,string?> dropped,Action link)
    {
        this.owner=owner;this.preferences=preferences;this.dropped=dropped;this.link=link;timer=new(){Interval=TimeSpan.FromMilliseconds(40)};timer.Tick+=(_,_)=>Poll();
        if(new WindowInteropHelper(owner).Handle!=IntPtr.Zero)Register();else owner.SourceInitialized+=(_,_)=>Register();timer.Start();
    }
    private void Register(){handle=new WindowInteropHelper(owner).Handle;source=HwndSource.FromHwnd(handle);source.AddHook(Hook);UpdateShortcut();}
    private bool IsExcludedApplication()=>foregroundIdentity.IsExcluded(preferences.Value.ShortcutExcludedApps);
    // A registered hotkey swallows its key before the foreground app sees it, so a fullscreen game keeps Ctrl+Shift+D,
    // and a topmost wheel above the game makes Windows compose its frames. Both pause while one is in front.
    private bool ShortcutsActive()=>preferences.Value.Enabled&&!DesktopGeometry.FullscreenForeground()&&!IsExcludedApplication();
    private void UpdateShortcut()
    {
        if(handle==IntPtr.Zero)return;
        var enabled=ShortcutsActive();
        if(shortcutEnabled!=enabled)
        {
            shortcutEnabled=enabled;
            if(LinkShortcutRegistered)UnregisterHotKey(handle,7701);
            LinkShortcutRegistered=false;
            hotkeyRetry.Reset();
        }
        var now=DateTimeOffset.UtcNow;
        if(!hotkeyRetry.ShouldAttempt(enabled,LinkShortcutRegistered,now))return;
        LinkShortcutRegistered=RegisterHotKey(handle,7701,0x4000|0x2|0x4,0x44);
        if(!LinkShortcutRegistered)hotkeyRetry.RecordFailure(now);
    }
    private IntPtr Hook(IntPtr window,int message,IntPtr w,IntPtr l,ref bool handled){if(message==0x0312&&w.ToInt32()==7701){if(ShortcutsActive()&&OwnerAvailable)link();handled=true;}return IntPtr.Zero;}
    private static bool Held(int key)=>(GetAsyncKeyState(key)&0x8000)!=0;
    private string? openedKind;
    private string Chord()=>DragChord.Name(Held(0x11),Held(0x10),Held(0x12));
    private void Poll()
    {
        UpdateShortcut();if(shortcutEnabled!=true||!OwnerAvailable){ClosePendingWheel();wheel?.Close();wheel=null;down=false;opened=false;hint=null;return;}var held=PrimaryMouseButton.IsPressed;GetCursorPos(out var point);
        if(!held){if(down){down=false;opened=false;hint=null;if(wheel is {IsVisible:true}){ClosePendingWheel();var old=wheel;dismissingWheel=old;dismiss=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};dismiss.Tick+=(_,_)=>ClosePendingWheel();dismiss.Start();}wheel=null;}return;}
        if(!down){ClosePendingWheel();down=true;start=point;opened=false;openedKind=null;hint=null;return;}
        // Holding another shortcut while the wheel is open switches it in place (Ctrl, Shift and Alt each pick their own wheel).
        if(opened){var next=DragChord.Wheel(Chord(),preferences.Value);if(next is not null&&next!=openedKind&&wheel is {IsVisible:true}){wheel.SwitchMode(next);openedKind=next;}return;}
        if(Math.Abs(point.X-start.X)+Math.Abs(point.Y-start.Y)<10)return;
        var chord=Chord();var p=preferences.Value;var kind=DragChord.Wheel(chord,p);if(kind is null)return;opened=true;openedKind=kind;if(InMoveSize())return;var origin=start;hint??=Task.Run(()=>LinkAt(origin));
        var sourceHint=hint;wheel=new GlobalDropWheel(kind,p.WheelScale,(data,id,link)=>dropped(id,data,link),dropping=>Resolved(sourceHint,dropping),()=>sourceHint?.IsCompleted!=false);wheel.Show();DesktopGeometry.PlaceWheel(wheel,point.X,point.Y,WheelPresentation.Diameter*p.WheelScale);
    }
    // The link lookup starts only once a chord matches, so a quick drop may arrive before it
    // finishes; give it a short, bounded wait then instead of dropping the link silently.
    private static string? Resolved(Task<string?>? hint,bool dropping)
    {
        if(hint is null)return null;if(dropping&&!hint.IsCompleted)try{hint.Wait(TimeSpan.FromMilliseconds(400));}catch(AggregateException){}
        return hint.IsCompletedSuccessfully?hint.Result:null;
    }
    private static string? LinkAt(NativePoint point)
    {
        try
        {
            var element=AutomationElement.FromPoint(new Point(point.X,point.Y));for(var n=0;n<7&&element is not null;n++,element=TreeWalker.ControlViewWalker.GetParent(element))
            {
                if(element.Current.IsPassword||element.Current.ControlType==ControlType.Edit)return null;
                if(element.TryGetCurrentPattern(ValuePattern.Pattern,out var value)&&WebMediaPayload.Parse(((ValuePattern)value).Current.Value) is {} result)return result.Url;
            }
            if(AccessibleObjectFromPoint(point,out var accessible,out var child)>=0)
            {
                try{for(var n=0;n<4;n++){var value=accessible.GetType().InvokeMember("accValue",System.Reflection.BindingFlags.GetProperty,null,accessible,[child])?.ToString();if(WebMediaPayload.Parse(value) is {} link)return link.Url;var parent=accessible.GetType().InvokeMember("accParent",System.Reflection.BindingFlags.GetProperty,null,accessible,null);if(parent is null)break;Marshal.FinalReleaseComObject(accessible);accessible=parent;child=0;}}finally{if(Marshal.IsComObject(accessible))Marshal.FinalReleaseComObject(accessible);}
            }
        }catch(ElementNotAvailableException){}catch(InvalidOperationException){}catch(COMException){}catch(System.Reflection.TargetInvocationException){}catch(MissingMethodException){}return null;
    }
    public void Dispose(){timer.Stop();ClosePendingWheel();wheel?.Close();if(handle!=IntPtr.Zero)UnregisterHotKey(handle,7701);source?.RemoveHook(Hook);}
}

internal sealed class GlobalDropWheel:Window
{
    internal string State=>$"entered={entered}, over={over}, dropped={dropCount}, choices={choices.Count}, selection={selection}, revealed={Revealed}, passThrough={passThrough}";private int entered,over,dropCount;
    // The wheel opens almost transparent and only appears once an OLE drag carrying a file or
    // link reaches it. Plain mouse drags with a modifier (text selection, scrollbars) and OLE
    // drags of other data, such as selected text or a Premiere clip, never show it.
    // Fully transparent layered pixels ignore hit tests, so keep a tiny non-zero opacity.
    private const double HiddenOpacity=.02;
    internal bool Revealed{get;private set;}
    // A hidden wheel is still the OLE target under the pointer and refuses drags it has nothing
    // for, so the app below never gets them (#768). Once a drag brings no file or link, and the
    // start point's link hint has settled, WS_EX_TRANSPARENT lets OLE find that app on the next
    // move. The window stays open until Poll closes it on release. The hint is read before Track
    // builds choices, so a link it delivers in between is seen on the next move instead of lost.
    // State is read off the UI thread, so it reports the flag PassThrough set; PassingThrough
    // reads the real window style and needs the UI thread.
    internal static bool PassesThrough(bool revealed,int choices,bool noTools,bool hintSettled)=>!revealed&&choices==0&&!noTools&&hintSettled;
    private volatile bool passThrough;internal bool PassingThrough{get{var handle=new WindowInteropHelper(this).Handle;return handle!=IntPtr.Zero&&(WindowManagement.Native.GetWindowLongPtr(handle,-20).ToInt64()&0x20)!=0;}}
    internal void PassThrough(){var handle=new WindowInteropHelper(this).Handle;if(handle==IntPtr.Zero||PassingThrough)return;_=WindowManagement.Native.SetWindowLongPtr(handle,-20,new nint(WindowManagement.Native.GetWindowLongPtr(handle,-20).ToInt64()|0x20));passThrough=PassingThrough;}
    // A wheel that had nothing to offer passed the drag through; it has to take events again before another mode can build its choices.
    private void ClearPassThrough(){if(!PassingThrough)return;var handle=new WindowInteropHelper(this).Handle;_=WindowManagement.Native.SetWindowLongPtr(handle,-20,new nint(WindowManagement.Native.GetWindowLongPtr(handle,-20).ToInt64()&~0x20L));passThrough=PassingThrough;}
    private void Settle(bool settled){if(choices.Count>0||noTools)Reveal();else if(PassesThrough(Revealed,choices.Count,noTools,settled))PassThrough();}
    private void Reveal(){if(Revealed)return;Revealed=true;foreach(var label in canvas.Children.OfType<Border>())label.Visibility=Visibility.Visible;WheelPresentation.Animate(this,HiddenOpacity);if(Opacity<1&&!HasAnimatedProperties)Opacity=1;}
    private string mode;private readonly Action<IDataObject,string,string?> chosen;private readonly Func<bool,string?> hint;private readonly Func<bool> hintSettled;private readonly Canvas canvas=new(){Width=540,Height=540,Background=Brushes.Transparent,AllowDrop=true};private string selection="";private IReadOnlyList<ToolChoice> choices=[];private string[] draggedFiles=[],resolvedFiles=[];
    public GlobalDropWheel(string mode,double scale,Action<IDataObject,string,string?> chosen,Func<bool,string?> hint,Func<bool> hintSettled)
    {
        this.mode=mode;this.chosen=chosen;this.hint=hint;this.hintSettled=hintSettled;Title="Nashi · "+mode;Width=Height=WheelPresentation.Diameter*scale;WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;ShowActivated=false;Topmost=true;AllowDrop=true;Content=new Viewbox{Child=canvas};Build([]);Opacity=HiddenOpacity;
        // Reveal only once the payload offers choices. On entry the pointer sits in the center,
        // so e.Effects is still None even for a valid file drag.
        DragEnter+=(_,e)=>{entered++;var settled=hintSettled();Track(e,hint(false));Settle(settled);};
        DragOver+=(_,e)=>{over++;var settled=hintSettled();Track(e,hint(false));Settle(settled);};
        // The link hint is resolved once here and handed on, so the drop waits for it at most once. If it changes
        // the wheel's choices, the drop is cancelled rather than running a tool the user never saw highlighted.
        Drop+=(_,e)=>{dropCount++;var stale=switched;var shown=choices.Select(c=>c.Id).ToArray();var link=hint(true);Track(e,link);var id=stale?null:WheelDrop.Accepted(shown,choices.Select(c=>c.Id),selection);if(stale)e.Effects=DragDropEffects.None;Close();if(id is not null)chosen(e.Data,id,link);e.Handled=true;};PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){Close();e.Handled=true;}};
    }
    // After a switch the wheel still shows the old mode until the next drag event rebuilds it, so a drop in between must not run the old selection.
    private bool switched;
    internal void SwitchMode(string next){if(mode==next)return;mode=next;Title="Nashi · "+next;selection="";Highlight(-1);switched=true;ClearPassThrough();}
    private void Track(DragEventArgs e,string? link)
    {
        // DragOver fires on every pointer move, so shortcuts are only resolved when the dragged files change.
        var dragged=e.Data.GetData(DataFormats.FileDrop) as string[]??[];if(!dragged.SequenceEqual(draggedFiles)){draggedFiles=dragged;resolvedFiles=ShellShortcut.Resolve(dragged);}
        var files=resolvedFiles;var dataLink=DragPayload.Parse(e.Data);var web=DragPayload.Parse(e.Data,link);var updated=Choices(files,dataLink,web);
        // Replacing the hit-test target during DragEnter causes OLE to enter
        // again instead of advancing to DragOver. Keep the visual tree stable
        // until the payload actually changes, and select on entry as well.
        // A file this mode has no tool for (an .ico, for example) still shows the wheel, with a message, so it does not look broken.
        var unsupported=files.Length>0&&files.All(p=>!Directory.Exists(p)||FeatureCatalog.Extension(p) is "pages" or "rtfd")&&updated.Count==0;
        // A real link drag keeps its downloads in every mode and is labelled "Web media", as on the Mac.
        var linkDrag=(files.Length==0||dataLink is not null)&&web is not null;
        if(!updated.SequenceEqual(choices)||unsupported!=noTools||linkDrag!=this.linkDrag){choices=updated;noTools=unsupported;this.linkDrag=linkDrag;Build(choices);}
        var p=e.GetPosition(canvas);var distance=(p-new Point(270,270)).Length;
        if(distance<108||distance>250||choices.Count==0){selection="";Highlight(-1);}
        else{var angle=(Math.Atan2(p.Y-270,p.X-270)*180/Math.PI-WheelPresentation.StartAngle(choices.Count)+360+180d/choices.Count)%360;var index=(int)(angle/(360d/choices.Count));var id=choices[index].Id;if(id!=selection){selection=id;Feedback.Play();}Highlight(index);}
        switched=false;e.Effects=selection.Length>0?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
    }
    private IReadOnlyList<ToolChoice> Choices(string[] files,WebMediaPayload? dataLink,WebMediaPayload? web)
    {
        // A link carried by the drag data itself (a browser drag) still wins, as before. A link only guessed from
        // the element under the start point (for example the NVIDIA App overlay) never hides dragged files.
        if(files.Length>0&&dataLink is null)
        {
            if(mode=="convert")return WheelPresentation.Visible(mode,FeatureCatalog.Formats(files).Select(f=>new ToolChoice("convert:"+f,f.ToUpperInvariant(),"↗")).ToArray());
            if(mode=="actions")return WheelPresentation.Visible(mode,WheelPresentation.ActionChoices);
            return WheelPresentation.Visible(mode,FeatureCatalog.Tools(files).Select(t=>new ToolChoice(t,FeatureCatalog.ToolNames[t],MainWindow.ToolSymbol(t))).ToArray());
        }
        if(web is null)return [];return web.Kind switch{"youtube"=>[new("download:video","Download Video","↓"),new("download:thumbnail","Download Thumbnail","▣"),new("download:audio","Download Audio","♫")],"instagramPhotos"=>[new("download:photos","Download Images","▣"),new("download:video","Download Video","↓"),new("download:audio","Download Audio","♫")],"instagramReel"=>[new("download:video","Download Video","↓"),new("download:audio","Download Audio","♫")],"image"=>[new("download:image","Download Image","↓")],_=>[new("download:video","Download Video","↓"),new("download:audio","Download Audio","♫") ]};
    }
    private void Highlight(int index){var paths=canvas.Children.OfType<System.Windows.Shapes.Path>().ToArray();for(var n=0;n<paths.Length;n++){paths[n].Fill=Theme.Brush(n==index?"Sage":"Inset");paths[n].Stroke=Theme.Brush(n==index?"Gold":"Line");}}
    private bool noTools,linkDrag;
    private void Build(IReadOnlyList<ToolChoice> tools)=>WheelPresentation.Draw(canvas,tools,linkDrag?"Web media":tools.Count==0?(noTools?WheelCustomization.NoTools:"Keep dragging\nDrop a file or link"):WheelCustomization.Title(mode),Revealed);
}
