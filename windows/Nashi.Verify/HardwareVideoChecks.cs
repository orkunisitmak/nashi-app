using Nashi.Core;

internal static class HardwareVideoChecks
{
    /// Argument rewriting needs no GPU, so these run identically on every machine.
    internal static void Run(Action<bool,string> check)
    {
        // The default H.264 branch at the default quality (CRF 35-0.8*23 = 16.6); the input path itself contains "-preset".
        string[] software=["-i",@"C:\Clips\-preset fast.mov","-map","0:v:0","-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2","-c:v","libx264","-preset","medium","-crf","16.6","-pix_fmt","yuv420p","-c:a","aac","-b:a","256k","-map_metadata","0"];
        var nvenc=HardwareVideo.Arguments(software,HardwareVideoEncoder.Nvenc);
        check(nvenc is not null&&nvenc.SequenceEqual(["-i",@"C:\Clips\-preset fast.mov","-map","0:v:0","-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2","-c:v","h264_nvenc","-preset","p4","-tune","hq","-rc","vbr","-b:v","0","-cq","22","-pix_fmt","yuv420p","-c:a","aac","-b:a","256k","-map_metadata","0"]),"NVENC arguments differ from the libx264 encode they replace: "+string.Join(' ',nvenc??[]));
        var qsv=HardwareVideo.Arguments(software,HardwareVideoEncoder.QuickSync);
        check(qsv is not null&&qsv.SequenceEqual(["-i",@"C:\Clips\-preset fast.mov","-map","0:v:0","-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2","-c:v","h264_qsv","-preset","medium","-global_quality","15","-pix_fmt","nv12","-c:a","aac","-b:a","256k","-map_metadata","0"]),"Quick Sync arguments differ from the libx264 encode they replace: "+string.Join(' ',qsv??[]));
        check(software[7]=="libx264","Rewriting changed the software arguments kept for the fallback");
        // Bitrate targets and two-pass encodes stay on libx264; so do every other codec and stream copies.
        check(HardwareVideo.Arguments(["-i","a.mp4","-c:v","libx264","-preset","medium","-b:v","800000","-pix_fmt","yuv420p","-pass","2"],HardwareVideoEncoder.Nvenc) is null,"A bitrate-targeted libx264 encode moved to the GPU");
        check(HardwareVideo.Arguments(["-i","a.mp4","-c:v","libvpx-vp9","-crf","21","-b:v","0"],HardwareVideoEncoder.Nvenc) is null,"A VP9 encode moved to the H.264 GPU encoder");
        check(HardwareVideo.Arguments(["-i","a.mp4","-map","0","-c","copy"],HardwareVideoEncoder.QuickSync) is null,"A stream copy was given a GPU encoder");
        // Matched on SSIM against libx264 -preset medium: NVENC CQ 22/28/34 for CRF 17/23/29 (1080p), Quick Sync ICQ 15 for CRF 16.6 (1080p and 4K), 24 for 23, 33 for 29.
        foreach(var (crf,cq,icq) in new[]{(12d,17,8),(16.6,22,15),(23d,28,24),(29d,34,33),(50d,51,51),(-10d,1,1)})
            check(HardwareVideo.QualityLevel(HardwareVideoEncoder.Nvenc,crf)==cq&&HardwareVideo.QualityLevel(HardwareVideoEncoder.QuickSync,crf)==icq,$"GPU quality for CRF {crf} drifted from the measured table");
    }

    /// An H.264 frame wider than 4096 pixels is past every NVENC and Quick Sync H.264 limit, so the GPU attempt fails on any
    /// machine, with or without a GPU, and the export must still arrive through libx264.
    internal static async Task RunMedia(Action<bool,string> check,string ffmpeg,string ffprobe,string directory)
    {
        var wide=Path.Combine(directory,"Wider than GPU limits.mkv");
        await ProcessRunner.RunAsync(ffmpeg,["-v","error","-f","lavfi","-i","testsrc=size=4112x16:rate=10:duration=0.3","-c:v","ffv1",wide]);
        foreach(var encoder in new[]{HardwareVideoEncoder.Nvenc,HardwareVideoEncoder.QuickSync})
        {
            var folder=Path.Combine(directory,"Fallback "+encoder);Directory.CreateDirectory(folder);var labels=new List<string>();
            var engine=new MediaEngine(ffmpeg,ffprobe,HardwareVideo.Fixed(encoder));
            var output=(await engine.ConvertAsync([wide],"mp4",folder,new(),new SyncProgress(p=>labels.Add(p.Label))))[0];
            var info=await engine.InspectAsync(output);
            check(info.Video is {Codec:"h264",Width:4112,Height:16}&&Directory.GetFiles(folder).Length==1,$"A {encoder} failure did not fall back to libx264 cleanly");
            check(labels.Any(l=>l.Contains("without the graphics card",StringComparison.Ordinal)),$"A {encoder} fallback was not reported in the progress label");
        }
        // An audio export never asks for the GPU, and a cancelled export stops waiting for the probe without failing it for later exports.
        var asked=0;var audioEngine=new MediaEngine(ffmpeg,ffprobe,_=>{asked++;return Task.FromResult<HardwareVideoEncoder?>(HardwareVideoEncoder.Nvenc);});
        var tone=Path.Combine(directory,"GPU tone.wav");await ProcessRunner.RunAsync(ffmpeg,["-v","error","-f","lavfi","-i","sine=duration=0.5","-c:a","pcm_s16le",tone]);
        await audioEngine.ConvertAsync([tone],"mp3",directory,new());check(asked==0,"An audio export waited for the GPU probe");
        // Cancel only once the export is actually waiting on the probe, so a slow FFprobe can't make this pass without reaching it.
        var never=new TaskCompletionSource<HardwareVideoEncoder?>();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var cancel=new CancellationTokenSource())
        {
            var stuck=new MediaEngine(ffmpeg,ffprobe,t=>{entered.TrySetResult();return never.Task.WaitAsync(t);});
            var export=stuck.ConvertAsync([wide],"mp4",Path.Combine(directory,"Fallback Nvenc"),new(),null,cancel.Token);
            var reached=await Task.WhenAny(entered.Task,export,Task.Delay(TimeSpan.FromSeconds(30)))==entered.Task;cancel.Cancel();var stopped=false;
            try{await export.WaitAsync(TimeSpan.FromSeconds(30));}catch(OperationCanceledException){stopped=true;}
            check(reached&&stopped&&!never.Task.IsCompleted,"Cancelling an export did not stop its wait for a slow GPU probe");
        }
        // On a PC with a working GPU encoder, an ordinary export runs on it and still produces H.264.
        if(await HardwareVideo.DetectAsync(ffmpeg) is {} found)
        {
            var clip=Path.Combine(directory,"GPU clip.mkv");await ProcessRunner.RunAsync(ffmpeg,["-v","error","-f","lavfi","-i","testsrc2=size=640x360:rate=30:duration=1","-c:v","ffv1",clip]);
            var labels=new List<string>();var engine=new MediaEngine(ffmpeg,ffprobe,HardwareVideo.Detected(ffmpeg));
            var output=(await engine.ConvertAsync([clip],"mp4",directory,new(),new SyncProgress(p=>labels.Add(p.Label))))[0];
            check((await engine.InspectAsync(output)).Video is {Codec:"h264",Width:640,Height:360}&&!labels.Any(l=>l.Contains("without the graphics card",StringComparison.Ordinal)),$"The detected {found} encoder did not export an ordinary clip");
        }
    }

    // Progress<T> posts to the thread pool, so labels could arrive after the check; this reports inline.
    private sealed class SyncProgress(Action<OperationProgress> report):IProgress<OperationProgress>{public void Report(OperationProgress value)=>report(value);}
}
