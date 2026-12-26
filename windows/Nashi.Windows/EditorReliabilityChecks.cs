using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nashi.Core;
namespace Nashi.Windows;

internal static class EditorReliabilityChecks
{
    private static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);yield return child;foreach(var nested in Children(child))yield return nested;}
    }
    private static Button PlaybackToggle(ToolEditor editor)=>Children(editor).OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="media.playback.toggle");
    private static bool ShowsState(ToolEditor editor)=>PlaybackToggle(editor) is var button&&button.Content as string==(editor.Playing?"Ⅱ":"▶")&&System.Windows.Automation.AutomationProperties.GetName(button)==L10n.Text(editor.Playing?"Pause":"Play");
    // Raises the thumb's own drag events, so the result does not depend on hitting a moving thumb with the pointer.
    internal static void Scrubber(ToolEditor editor,Action<bool,string> check)
    {
        Button Find(string label)=>Children(editor).OfType<Button>().Single(b=>b.Content as string==label);
        var scrub=Children(editor).OfType<Slider>().Single(s=>s.ToolTip as string=="Preview position");var player=Children(editor).OfType<MediaElement>().Single();
        var toggle=PlaybackToggle(editor);var range=Find("Play selected range");var reset=Find("↶ Reset");
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Hold()=>scrub.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0,0));
        void Release()=>scrub.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0,0,false));
        void PlayFrom(double seconds){if(editor.Playing)Click(toggle);editor.SeekForTest(seconds);Click(toggle);}
        if(editor.Playing)Click(toggle);editor.FieldForTest("Start").Text="0";editor.FieldForTest("End").Text="2";Click(range);Hold();
        check(!editor.Playing,"Holding the scrubber did not pause playback");Release();
        check(editor.Playing&&editor.PlayingRangeForTest,"Clicking the scrubber thumb dropped the range limit during range playback");
        PlayFrom(1);Hold();scrub.Value=scrub.Maximum;Release();
        check(!editor.Playing,"Releasing the scrubber at the end still counted as playing");
        Click(toggle);DesktopInput.Pump();check(editor.Playing&&editor.PreviewSeconds<1.5,"One press did not restart playback after scrubbing to the end");
        PlayFrom(4.9);player.RaiseEvent(new RoutedEventArgs(MediaElement.MediaEndedEvent));Click(toggle);DesktopInput.Pump();
        check(editor.Playing&&editor.PreviewSeconds<1.5,"One press did not restart a file that ended before its reported duration");
        PlayFrom(1);Hold();Click(toggle);Click(toggle);Release();DesktopInput.Pump();
        check(!editor.Playing,"Pausing while the scrubber was held was undone on release");
        PlayFrom(1);Hold();scrub.Value=3;Click(reset);Release();DesktopInput.Pump();
        check(!editor.Playing&&editor.PreviewSeconds<.05,"Reset while the scrubber was held did not stay stopped at the start");
    }
    // Uses the real pointer, because the strip and the range handles are told apart by where the press lands.
    internal static void PlayheadStrip(ToolEditor editor,Action<bool,string> check)
    {
        const double lane=27,strip=60;var timeline=editor.Timeline;var player=Children(editor).OfType<MediaElement>().Single();var toggle=PlaybackToggle(editor);
        var changes=0;var seeks=0;timeline.Changed+=(_,_)=>changes++;timeline.Scrubbed+=_=>seeks++;
        void Toggle()=>toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Point At(double seconds,double y)=>new(12+(timeline.ActualWidth-24)*seconds/timeline.Duration,y);
        bool Near(double a,double b)=>Math.Abs(a-b)<.1;
        bool RangeIs(double start,double end)=>Near(timeline.Start,start)&&Near(timeline.End,end);
        string State()=>$"; range={timeline.Start:0.###}-{timeline.End:0.###}; playhead={timeline.Playhead:0.###}; preview={editor.PreviewSeconds:0.###}; changes={changes}; seeks={seeks}";
        if(editor.Playing)Toggle();editor.Activate();editor.FieldForTest("Start").Focus();editor.FieldForTest("Start").Text="1";editor.FieldForTest("End").Text="4";
        timeline.Focus();timeline.BringIntoView();DesktopInput.Pump();check(RangeIs(1,4),"The strip checks did not start from the typed range"+State());

        // Press exactly under each handle, where a mix-up would grab it.
        foreach(var under in new[]{1d,4d})
        {
            changes=seeks=0;DesktopInput.Drag(timeline,At(under,strip),At(under,strip));
            check(changes==0&&timeline.Start==1&&timeline.End==4&&seeks>0&&Near(editor.PreviewSeconds,under)&&Near(timeline.Playhead,under),$"Clicking the strip under {under} s moved a handle or did not seek"+State());
        }
        changes=seeks=0;DesktopInput.Drag(timeline,At(1,strip),At(4,strip));
        check(changes==0&&timeline.Start==1&&timeline.End==4&&Near(editor.PreviewSeconds,4)&&Near(timeline.Playhead,4),"Dragging along the strip moved a handle or did not seek"+State());
        changes=seeks=0;DesktopInput.Drag(timeline,At(4,strip),At(2,lane));
        check(changes==0&&timeline.Start==1&&timeline.End==4&&Near(editor.PreviewSeconds,2),"A strip drag that ended over the range moved a handle"+State());

        // Release each range drag over the strip, where a mix-up would seek.
        changes=seeks=0;DesktopInput.Drag(timeline,At(1,lane),At(2,strip));check(seeks==0&&changes>0&&RangeIs(2,4),"Dragging the start handle seeked through the strip"+State());
        changes=seeks=0;DesktopInput.Drag(timeline,At(4,lane),At(3.5,strip));check(seeks==0&&changes>0&&RangeIs(2,3.5),"Dragging the end handle seeked through the strip"+State());
        changes=seeks=0;DesktopInput.Drag(timeline,At(2.75,lane),At(3.25,strip));check(seeks==0&&changes>0&&RangeIs(2.5,4),"Dragging the whole range seeked through the strip"+State());

        // For a moment after a seek the slider keeps its value while the preview moves on. A press at that value must still seek.
        var scrub=Children(editor).OfType<Slider>().Single(s=>s.ToolTip as string=="Preview position");
        DesktopInput.MovePointer(timeline.PointToScreen(new Point(4,strip)));DesktopInput.Pump(50);
        scrub.Value=1;scrub.Value=0;player.Position=TimeSpan.FromSeconds(2);
        check(scrub.Value==0&&Near(editor.PreviewSeconds,2),"The preview did not move ahead of the slider"+State());
        try{DesktopInput.HoldMouse(true);DesktopInput.Pump(80);}finally{DesktopInput.HoldMouse(false);DesktopInput.Pump();}
        check(editor.PreviewSeconds<.1,"Pressing the strip where the slider already was did not seek"+State());

        editor.SeekForTest(0);Toggle();check(editor.Playing,"Playback did not start before the strip was held");
        DesktopInput.MovePointer(timeline.PointToScreen(At(1,strip)));DesktopInput.Pump(50);
        try{DesktopInput.HoldMouse(true);DesktopInput.Pump();check(timeline.Scrubbing&&!editor.Playing&&player.IsMuted,"Holding the strip did not pause and mute playback"+State());}
        finally{DesktopInput.HoldMouse(false);DesktopInput.Pump();}
        check(!timeline.Scrubbing&&editor.Playing&&!player.IsMuted,"Releasing the strip did not resume playback with sound"+State());
        Toggle();check(!editor.Playing,"Playback did not pause after the strip was released");
    }
    internal static void Run(string root,Action<bool,string> check)
    {
        void Trace(string phase)=>File.AppendAllText(Path.Combine(root,"editor-progress.log"),$"{DateTimeOffset.UtcNow:O} {phase}{Environment.NewLine}");
        using var editorWatchdog=new System.Threading.Timer(_=>{File.WriteAllText(Path.Combine(root,"editor-timeout.txt"),"Editor reliability checks exceeded 180 seconds. See editor-progress.log.");DesktopInput.HoldMouse(false);Environment.Exit(1);},null,TimeSpan.FromSeconds(180),System.Threading.Timeout.InfiniteTimeSpan);
        // A large photo is scaled down for OCR and its size rounded to whole pixels, so regions found at the scaled
        // edge must still map back inside the photo, or saving refuses the redaction.
        var mapped=NativePdf.ScaleRegions([new Rect(0,860,100,7),new Rect(2590,0,20,10),new Rect(2700,900,10,10)],10001,3334,2600,867);
        check(mapped.Length==2&&mapped.All(r=>r.X>=0&&r.Y>=0&&r.Right<=10001&&r.Bottom<=3334)&&Math.Abs(mapped[0].Bottom-3334)<0.001&&Math.Abs(mapped[1].Right-10001)<0.001,"OCR regions on a scaled photo stay inside the photo");
        Trace("START audio editor");
        var audio=Path.Combine(root,"Reliability.wav");
        using(var writer=new BinaryWriter(File.Create(audio)))
        {
            const int samples=44100*5;writer.Write("RIFF"u8);writer.Write(36+samples*2);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(44100);writer.Write(88200);writer.Write((short)2);writer.Write((short)16);writer.Write("data"u8);writer.Write(samples*2);writer.Write(new byte[samples*2]);
        }
        var owner=new Window{Width=600,Height=400};owner.Show();
        var editor=new ToolEditor(owner,"trimAudio","Trim Audio",audio,new MediaInfo(5,new FileInfo(audio).Length,[new MediaStream(0,"audio","pcm_s16le",null,null,false)]));
        try
        {
            editor.Show();DesktopInput.Pump();
            var play=Children(editor).OfType<Button>().Single(b=>b.Content as string=="Play selected range");
            foreach(var end in new[]{"invalid","NaN","Infinity","-1","0","6"})
            {
                editor.FieldForTest("End").Text=end;
                Exception? failure=null;try{play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}catch(Exception error){failure=error;}
                check(failure is null&&!editor.Playing,"Invalid range playback escaped the editor: "+end+" "+failure?.Message);
            }
            var playToggle=PlaybackToggle(editor);var toggleWidth=playToggle.ActualWidth;check(!editor.Playing&&ShowsState(editor),"The playback button did not start as Play");
            editor.SeekForTest(0);editor.FieldForTest("End").Focus();editor.FieldForTest("End").Text="00:02.500";playToggle.Focus();DesktopInput.Pump();
            check(Math.Abs(editor.PreviewSeconds-2.5)<.05,"Focusing Play after editing an endpoint did not seek to the edited time");
            playToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));check(editor.Playing,"Play did not start after editing an endpoint");
            DesktopInput.Pump();check(ShowsState(editor)&&playToggle.ActualWidth==toggleWidth,"The playback button did not change to Pause at the same width");
            Children(editor).OfType<MediaElement>().Single().RaiseEvent(new RoutedEventArgs(MediaElement.MediaEndedEvent));check(!editor.Playing&&ShowsState(editor),"The playback button did not return to Play when the media ended");
            playToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));check(editor.Playing&&ShowsState(editor),"Play did not restart after the media ended");
            playToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));check(!editor.Playing&&ShowsState(editor),"Play/Pause did not pause after the edited endpoint was previewed");
            editor.FieldForTest("Start").Text="00:01.250";editor.FieldForTest("End").Text="00:04.500";
            check(editor.AcceptForTest()&&Math.Abs(editor.MediaOptions.Start-1.25)<.001&&Math.Abs(editor.MediaOptions.End!.Value-4.5)<.001,"Trim fields did not accept mm:ss.fff");
            editor.FieldForTest("End").Focus();editor.FieldForTest("End").Text="00:03.750";editor.Timeline.Focus();DesktopInput.Pump();
            check(Math.Abs(editor.PreviewSeconds-3.75)<.05,"Typing a trim endpoint did not update the preview");
            editor.SeekForTest(2.5);editor.FieldForTest("Start").Focus();editor.FieldForTest("Start").Text="00:01.250";
            var setStart=Children(editor).OfType<Button>().Single(b=>b.Content as string=="Set Start Here");setStart.Focus();DesktopInput.Pump();setStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(editor.FieldForTest("Start").Text=="00:02.500"&&Math.Abs(editor.PreviewSeconds-2.5)<.05,"Set Start Here did not preserve the playhead frame: start="+editor.FieldForTest("Start").Text+"; preview="+editor.PreviewSeconds);
            editor.SeekForTest(4.25);var setEnd=Children(editor).OfType<Button>().Single(b=>b.Content as string=="Set End Here");setEnd.Focus();DesktopInput.Pump();setEnd.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(editor.FieldForTest("End").Text=="00:04.250"&&Math.Abs(editor.PreviewSeconds-4.25)<.05,"Set End Here did not preserve the playhead frame");
            editor.FieldForTest("Start").Text="0";editor.FieldForTest("End").Text="2";editor.SeekForTest(0);DesktopInput.Pump(300);play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(editor.Playing&&ShowsState(editor),"Valid range playback did not start after correcting invalid input");
            editor.FieldForTest("End").Focus();editor.Timeline.Focus();DesktopInput.Pump();
            check(editor.Playing&&editor.PlayingRangeForTest,"Leaving an unchanged End field dropped the range limit during range playback");
            editor.FieldForTest("End").Focus();editor.FieldForTest("End").Text="00:01.500";editor.Timeline.Focus();DesktopInput.Pump();
            check(!editor.Playing&&Math.Abs(editor.PreviewSeconds-1.5)<.05,"Editing End during range playback kept playing past the selected range");
            editor.FieldForTest("End").Text="2";editor.SeekForTest(0);DesktopInput.Pump(300);play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(editor.Playing,"Range playback did not restart after an endpoint edit");
            editor.FieldForTest("End").Text="editing";DesktopInput.Pump(250);
            check(editor.IsVisible,"Editing the range during playback closed the editor");
            editor.Timeline.Focus();DesktopInput.Key(editor,Key.Space);
            check(!editor.Playing,"Space did not pause after editing a playing range; active="+editor.IsActive+"; focus="+Keyboard.FocusedElement?.GetType().Name+"; timelineFocused="+editor.Timeline.IsKeyboardFocusWithin);
            editor.FieldForTest("Start").Text="invalid";editor.Timeline.Focus();DesktopInput.Key(editor,Key.O);
            check(editor.IsVisible&&!editor.Playing,"Mark Out crashed on an invalid Start field");
            editor.FieldForTest("Start").Text="0";editor.FieldForTest("End").Text="5";
            var scrub=Children(editor).OfType<Slider>().Single(s=>s.ToolTip as string=="Preview position");scrub.Focus();var value=scrub.Value;
            DesktopInput.Key(editor,Key.Right);
            check(scrub.Value>value&&scrub.Value-value<1&&Math.Abs(editor.PreviewSeconds-scrub.Value)<.05,"Focused scrubber did not seek using its own keyboard increment");
            Scrubber(editor,check);PlayheadStrip(editor,check);
            var silence=Children(editor).OfType<CheckBox>().Single(c=>c.Content as string=="Remove silence at the beginning and end");silence.IsChecked=true;
            Children(editor).OfType<Button>().Single(b=>b.Content as string=="↶ Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(silence.IsChecked==false&&!editor.Playing&&editor.FieldForTest("Start").Text=="00:00.000"&&editor.FieldForTest("End").Text=="00:05.000","Reset retained media options or playback state");
            var preferences=new PreferencesStore(Path.Combine(root,"Reset profiles"));preferences.SetProfile("wav",new(Quality:.62,SampleDepth:"pcm24",PreserveMetadata:false));
            var convert=new ToolEditor(owner,"convert","Convert",audio,new MediaInfo(5,new FileInfo(audio).Length,[new MediaStream(0,"audio","pcm_s16le",null,null,false)]),outputFormats:["wav"]);
            try
            {
                convert.ConfigureProfiles(preferences,"wav");convert.Show();DesktopInput.Pump();convert.FieldForTest("Quality (%)").Text="20";
                Children(convert).OfType<ComboBox>().Single(c=>c.Items.Contains("pcm24")).SelectedItem="pcm16";
                Children(convert).OfType<Button>().Single(b=>b.Content as string=="↶ Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(convert.FieldForTest("Quality (%)").Text=="62"&&!convert.PreserveImageMetadata&&Children(convert).OfType<ComboBox>().Single(c=>c.Items.Contains("pcm24")).SelectedItem as string=="pcm24","Reset did not restore the selected format's saved profile");
            }
            finally{convert.Close();}
            var pixels=System.Windows.Media.Imaging.BitmapSource.Create(100,60,96,96,PixelFormats.Bgra32,null,new byte[100*60*4],100*4);pixels.Freeze();
            // A slow STA photo render must not block the WPF dispatcher or use an MTA thread.
            using(var started=new ManualResetEventSlim(false))
            using(var release=new ManualResetEventSlim(false))
            {
                var caller=Thread.CurrentThread.ManagedThreadId;
                var work=MainWindow.OnStaAsync(()=>
                {
                    started.Set();
                    if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Photo worker fixture was not released.");
                    var rotated=ImageEngine.Rotate(pixels,45);
                    return(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA&&Thread.CurrentThread.ManagedThreadId!=caller,rotated.PixelWidth,rotated.PixelHeight);
                });
                try
                {
                    check(started.Wait(TimeSpan.FromSeconds(5)),"STA photo renderer did not start");
                    var uiProgress=false;owner.Dispatcher.BeginInvoke(new Action(()=>uiProgress=true));DesktopInput.Pump(150);
                    check(uiProgress&&!work.IsCompleted,"An in-flight photo render blocked the WPF dispatcher");
                }
                finally{release.Set();}
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while(!work.IsCompleted&&timer.Elapsed<TimeSpan.FromSeconds(15))DesktopInput.Pump(100);
                check(work.IsCompletedSuccessfully&&work.Result.Item1&&work.Result.PixelWidth==114&&work.Result.PixelHeight==114,
                    "Background STA photo render did not match 45-degree export: "+work.Exception?.GetBaseException().Message);
            }
            Trace("START photo editor");var image=Path.Combine(root,"Reliability.png");ImageEngine.Save(pixels,image,"png");var photo=new ToolEditor(owner,"editImage","Edit Photo",image,preview:pixels);
            try
            {
                Trace("photo show and invalid rotation");photo.Show();DesktopInput.Pump();photo.FieldForTest("Degrees").Text="invalid";var rotate=Children(photo).OfType<Button>().Single(b=>b.Content as string=="Rotate Right");
                Exception? failure=null;try{rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}catch(Exception error){failure=error;}
                check(failure is null&&photo.FieldForTest("Width").Text=="100","Invalid photo rotation escaped the editor or partially changed dimensions");
                photo.FieldForTest("Degrees").Text="0";rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(photo.FieldForTest("Degrees").Text=="90"&&photo.FieldForTest("Width").Text=="60","Photo rotation did not recover after correcting invalid input");
                Trace("photo first image export");photo.AcceptForTest();var turned=ImageEngine.Load(ImageEngine.Apply("editImage",[image],root,photo.ImageOptions)[0]);
                check(turned.PixelWidth==60&&turned.PixelHeight==100,$"Rotate Right distorted the photo to {turned.PixelWidth}×{turned.PixelHeight}");
                Children(photo).OfType<Button>().Single(b=>b.Content as string=="↶ Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Trace("photo reset and 45-degree preview");
                // A deliberately slow real STA render must not make this smoke test read a stale preview.
                photo.PhotoWorkerGateForTest=()=>Thread.Sleep(4000);
                photo.FieldForTest("Degrees").Text="45";Trace("45-degree field set; pumping WPF dispatcher");
                var previewImage=(Image)Children(photo).OfType<Canvas>().First(c=>c.Children.Count>0&&c.Children[0] is Image).Children[0];
                var previewWait=System.Diagnostics.Stopwatch.StartNew();
                while(previewImage.Source is not System.Windows.Media.Imaging.BitmapSource{PixelWidth:114,PixelHeight:114}
                    &&previewWait.Elapsed<TimeSpan.FromSeconds(15))DesktopInput.Pump(100);
                Trace("45-degree dispatcher pump returned");photo.AcceptForTest();Trace("45-degree editor options accepted");
                Trace("photo second image export");var tilted=ImageEngine.Load(ImageEngine.Apply("editImage",[image],root,photo.ImageOptions)[0]);
                check(photo.IsVisible&&tilted.PixelWidth==114&&tilted.PixelHeight==114,$"A 45° photo rotation crashed the preview or lost the turned corners: {tilted.PixelWidth}×{tilted.PixelHeight}");
                var shown=(System.Windows.Media.Imaging.BitmapSource)previewImage.Source;
                check(shown.PixelWidth==114&&shown.PixelHeight==114,$"The 45° preview ({shown.PixelWidth}×{shown.PixelHeight}) differs from the exported photo");
            }
            finally{photo.PhotoWorkerGateForTest=null;Trace("photo close");photo.Close();}
            Trace("START single-image resize editor");var single=new ToolEditor(owner,"resize","Resize",image,preview:pixels);
            try
            {
                single.Show();DesktopInput.Pump();single.FieldForTest("Height").Text="30";single.AcceptForTest();var exact=ImageEngine.Load(ImageEngine.Apply("resize",[image],root,single.ImageOptions)[0]);
                check(exact.PixelWidth==100&&exact.PixelHeight==30,$"Resizing one image ignored the typed size: {exact.PixelWidth}×{exact.PixelHeight}");
            }
            finally{single.Close();}
            // Default ranges show milliseconds and can round just past ffprobe's duration.
            var rounded=new ToolEditor(owner,"trimAudio","Trim Audio",audio,new MediaInfo(4.9876,new FileInfo(audio).Length,[new MediaStream(0,"audio","pcm_s16le",null,null,false)]));
            try
            {
                rounded.Show();DesktopInput.Pump();Exception? failure=null;try{rounded.AcceptForTest();}catch(Exception error){failure=error;}
                check(failure is null&&rounded.MediaOptions.End<=4.9876,"The untouched trim range was rejected or ran past the media: End="+rounded.FieldForTest("End").Text+" "+failure?.Message);
                rounded.FieldForTest("Start").Text="4.9875";rounded.FieldForTest("End").Text="4.988";failure=null;try{rounded.AcceptForTest();}catch(ArgumentException error){failure=error;}
                check(failure is not null,"A range that is too short once End is clamped to the media was accepted");
                rounded.FieldForTest("Start").Text="1.1";rounded.FieldForTest("End").Text="1.15";failure=null;try{rounded.AcceptForTest();}catch(ArgumentException error){failure=error;}
                check(failure is null,"A 50 ms range was refused by floating-point rounding: "+failure?.Message);
            }
            finally{rounded.Close();}
            var bleep=new ToolEditor(owner,"redactAudio","Bleep Audio",audio,new MediaInfo(5,new FileInfo(audio).Length,[new MediaStream(0,"audio","pcm_s16le",null,null,false)]));
            try
            {
                bleep.Show();DesktopInput.Pump();bleep.FieldForTest("Start").Text="1";bleep.FieldForTest("End").Text="2";
                Children(bleep).OfType<Button>().Single(b=>b.Content as string=="Add selected range").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bleep.FieldForTest("Start").Text="3";bleep.FieldForTest("End").Text="1";Exception? failure=null;try{bleep.AcceptForTest();}catch(Exception error){failure=error;}
                check(failure is null&&bleep.MediaOptions.AudioRedactions is [{Start:1,End:2}],"Bleep Audio checked the playback selection instead of the added ranges: "+failure?.Message);
            }
            finally{bleep.Close();}
            var tall=System.Windows.Media.Imaging.BitmapSource.Create(60,100,96,96,PixelFormats.Bgra32,null,new byte[60*100*4],60*4);var portrait=Path.Combine(root,"Reliability portrait.png");ImageEngine.Save(tall,portrait,"png");
            var batch=new ToolEditor(owner,"compress","Compress",image,preview:pixels,inputs:[image,portrait]);
            try
            {
                batch.Show();DesktopInput.Pump();batch.AcceptForTest();var kept=ImageEngine.Apply("compress",[image,portrait],root,batch.ImageOptions).Select(ImageEngine.Load).ToArray();
                check(kept[0].PixelWidth==100&&kept[0].PixelHeight==60&&kept[1].PixelWidth==60&&kept[1].PixelHeight==100,"Batch compression stretched images to the first image's size");
                Children(batch).OfType<ComboBox>().Single(c=>c.Items.Contains("50%")).SelectedItem="50%";batch.AcceptForTest();var halved=ImageEngine.Apply("compress",[image,portrait],root,batch.ImageOptions).Select(ImageEngine.Load).ToArray();
                check(halved[0].PixelWidth==50&&halved[0].PixelHeight==30&&halved[1].PixelWidth==30&&halved[1].PixelHeight==50,"A size preset was not applied to each image's own dimensions");
            }
            finally{batch.Close();}
            var widths=new ToolEditor(owner,"resize","Resize",image,preview:pixels,inputs:[image,portrait]);
            try
            {
                widths.Show();DesktopInput.Pump();widths.FieldForTest("Width").Text="50";widths.AcceptForTest();var narrowed=ImageEngine.Apply("resize",[image,portrait],root,widths.ImageOptions).Select(ImageEngine.Load).ToArray();
                check(narrowed[0].PixelWidth==50&&narrowed[0].PixelHeight==30&&narrowed[1].PixelWidth==50&&narrowed[1].PixelHeight==83,"A batch width change did not keep each image's proportions");
            }
            finally{widths.Close();}
            var flattened=Path.Combine(root,"Reliability transparent.jpg");ImageEngine.Save(pixels,flattened,"jpg");var corner=new byte[4];new System.Windows.Media.Imaging.FormatConvertedBitmap(ImageEngine.Load(flattened),PixelFormats.Bgra32,null,0).CopyPixels(new Int32Rect(0,0,1,1),corner,4,0);
            check(corner[0]>245&&corner[1]>245&&corner[2]>245,"Transparent pixels turned black in a JPEG export");
            var cover=new ToolEditor(owner,"redactImage","Redact Photo",image,preview:pixels);
            try
            {
                cover.Show();DesktopInput.Pump();var canvas=Children(cover).OfType<Canvas>().First(c=>c.Children.Count>0&&c.Children[0] is Image);var shapes=canvas.Children.Count;
                foreach(var routed in new[]{UIElement.MouseLeftButtonDownEvent,UIElement.MouseLeftButtonUpEvent})canvas.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=routed});
                check(canvas.Children.Count==shapes,"A click without a drag left a redaction box that is never exported");
            }
            finally{cover.Close();}
            var annotate=new ToolEditor(owner,"annotate","Annotate Photo",image,preview:pixels);
            try
            {
                annotate.Show();DesktopInput.Pump();var canvas=Children(annotate).OfType<Canvas>().First(c=>c.Children.Count>0&&c.Children[0] is Image);var mode=Children(annotate).OfType<ComboBox>().Single(c=>c.Items.Contains("Marker"));
                var notImage=Path.Combine(root,"Reliability not an image.png");File.WriteAllText(notImage,"not an image");
                foreach(var unreadable in new[]{notImage,Path.Combine(root,"Reliability missing.png")}){Exception? failure=null;try{annotate.ChooseAnnotationImageForTest(unreadable);}catch(Exception error){failure=error;}check(failure is IOException or NotSupportedException&&mode.SelectedItem as string=="Marker","An unreadable annotation image was not rejected when chosen: "+Path.GetFileName(unreadable)+" "+failure?.GetType().Name);}
                var sticker=Path.Combine(root,"Reliability sticker.png");File.Copy(image,sticker,true);annotate.ChooseAnnotationImageForTest(sticker);File.Delete(sticker);var shapes=canvas.Children.Count;
                Exception? placing=null;try{foreach(var routed in new[]{UIElement.MouseLeftButtonDownEvent,UIElement.MouseLeftButtonUpEvent})canvas.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=routed});}catch(Exception error){placing=error;}
                check(placing is null&&mode.SelectedItem as string=="Image"&&canvas.Children.Count==shapes+1&&canvas.Children[^1] is Image{Source:System.Windows.Media.Imaging.BitmapSource{PixelWidth:100}},"Placing an annotation image reread the file after it was chosen: "+placing?.GetType().Name);
            }
            finally{annotate.Close();}
            var video=new ToolEditor(owner,"redactVideo","Redact Video",audio,new MediaInfo(5,new FileInfo(audio).Length,[new MediaStream(0,"video","h264",100,60,false)]),pixels);
            try
            {
                video.Show();DesktopInput.Pump();Exception? failure=null;try{video.AcceptForTest();}catch(ArgumentException error){failure=error;}
                check(failure?.Message=="Drag an area first.","Redact Video accepted a save without any drawn area");
            }
            finally{video.Close();}
        }
        finally{editor.Close();owner.Close();}
    }
}
