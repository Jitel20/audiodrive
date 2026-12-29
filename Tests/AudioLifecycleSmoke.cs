using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AudioDrive;

static class AudioLifecycleSmoke {
    static void Check(bool ok,string message) {
        if(!ok) throw new Exception(message);
    }

    internal static void Run(string game) {
        var hints=new TripSpeech();
        hints.Enqueue(SpeechGroup.Surroundings,"shop",0,1);
        hints.Enqueue(SpeechGroup.Road,"old",0,1);
        hints.Enqueue(SpeechGroup.Road,"new",10,1);
        Check(hints.Take(20,out var next,out _) && next.Text=="new","latest street before landmarks");
        hints.Started(20,2000);
        hints.Enqueue(SpeechGroup.Navigation,"turn",30,1);
        Check(hints.Take(40,out next,out bool interrupt) && interrupt && next.Text=="turn","navigation preempts street");
        hints.Reserve(50,2000,false);
        hints.Enqueue(SpeechGroup.Navigation,"outdated",60,10);
        Check(!hints.Take(80,out _,out _) && !hints.Take(2051,out _,out _),"request protected and accelerated hints expire");
        hints.Enqueue(SpeechGroup.Road,"before stop",2060,1);
        hints.Reserve(2070,100,true);
        Check(!hints.Take(2200,out _,out _),"stop clears stale hints");
        hints.Enqueue(SpeechGroup.Navigation,"before menu",2300,1);
        hints.Clear();
        Check(!hints.Take(2400,out _,out _),"menu clears pending hints");
        var duck=new SpeechDucking();
        duck.Begin(24000,true);
        Check(duck.Active,"speech starts ducking");
        duck.StopSapi();
        Check(!duck.Active,"Ctrl releases SAPI ducking");
        duck.Begin(24000);
        duck.Begin(24000,true);
        duck.StopSapi();
        Check(duck.Active,"screen reader keeps independent ducking");
        duck.Clear();
        Check(!duck.Active,"trip reset cancels ducking");
        var fifo=new StereoBuffer(3);
        byte[] data={1,0,255,255,2,0,254,255,3,0,253,255};
        for(int i=0;i<1000;i++) {
            fifo.Write(data.AsSpan(0,8));
            Check(fifo.TryRead(out var l,out var r) && l==1 && r==-1,"first pair");
            fifo.Write(data.AsSpan(8));
            Check(fifo.TryRead(out l,out r) && l==2 && r==-2,"stereo wraparound");
            Check(fifo.TryRead(out l,out r) && l==3 && r==-3 && fifo.Count==0,"last pair");
        }
        fifo.Write(data);
        bool overflow=false;
        try { fifo.Write(data); } catch(ArgumentException) { overflow=true; }
        Check(overflow && fifo.Count==6,"full buffer preserves unread frames");
        fifo.Clear();
        Check(!fifo.TryRead(out var left,out var right) && left==0 && right==0,"retuning clears decoded frames");
        var requests=new AudioRequests();
        var mix=new AudioMix(Path.Combine(game,"Audio"));
        var output=new short[AudioMix.Rate*2];
        requests.Post(Cue.Stamp,0,false,250);
        requests.Drain(mix,false,false);
        requests.Post(Cue.Stamp,0,false,0);
        requests.EndTrip();
        requests.Drain(mix,false,false);
        mix.Render(output,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(output.All(s=>s==0),"old delayed and pending effects discarded");
        requests.EndTrip();
        requests.Post(Cue.MenuMove,0,false,0);
        requests.Drain(mix,false,false);
        mix.Render(output,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(output.Any(s=>s!=0),"new menu effect survives reset");
        Console.WriteLine("PASS trip audio reset, independent speech ducking and stereo frame boundaries.");
        var far=new RadioStation(new[]{"A","95","Far","0.4","0",""});
        var near=new RadioStation(new[]{"B","95","Near","0.1","0",""});
        using(var dial=new RadioReceiver(game,new[]{far,near})) {
            dial.Position(0,0);
            Check(dial.Available().Single()==near,"nearest co-channel station");
            dial.Position(0.5,0);
            Check(dial.Available().Single()==far,"nearest station changes after movement");
        }
        CheckVehicleChanges(game,near,far);
        CheckDecoder(game);
    }

    static void CheckVehicleChanges(string game,RadioStation car,RadioStation taxi) {
        var night=new RadioStation(new[]{"Site","810","Night","0","0","","Mw"});
        using var radio=new RadioReceiver(game,new[]{car,taxi,night});
        radio.Position(0,0);
        radio.Tune(car);
        radio.ChangeMode(RadioMode.Am);
        radio.Position(4,0,23);
        radio.Tune(night);
        using(radio.LeaveVehicle()) {
            Check(radio.Status=="Радио выключено" && radio.Selected==null,"no car radio inside base");
            for(int leg=0;leg<3;leg++) {
                using(radio.LeaveVehicle()) {
                    radio.Position(0,0);
                    Check(radio.Mode==RadioMode.Fm && radio.Selected==null && radio.Status=="Радио выключено",
                        "each taxi and service starts with a separate silent receiver");
                    radio.Tune(taxi);
                }
                Check(radio.Status=="Радио выключено" && radio.TakeNotice()==null && radio.Selected==null,
                    "no audio or notices between journeys or during the report");
            }
        }
        radio.Position(4,0,12);
        Check(radio.Mode==RadioMode.Am && radio.Selected==night && radio.TakeNotice()=="Сигнал потерян",
            "coverage is recalculated at current time after overnight stay");
        radio.Position(0,0);
        radio.ChangeMode(RadioMode.Fm);
        Check(radio.Selected==car,"the taxi cannot overwrite the private car preset");
        radio.Stop();
        using(radio.LeaveVehicle()) {}
        radio.Position(0,0);
        Check(radio.Status=="Радио выключено" && radio.Selected==car,"manual power off survives a visit");
        radio.Toggle();
        using(radio.LeaveVehicle()) radio.ResetPosition();
        radio.Position(0,0);
        Check(radio.Selected==null && radio.Status=="Радио выключено","closing a trip prevents stale receiver restoration");
        Console.WriteLine("PASS car, base, taxis, service, report, AM time changes and trip cancellation.");
    }

    static void CheckDecoder(string game) {
        // Use only the loopback interface and a local PCM test signal.
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        var station=new RadioStation(new[]{"Test","95","Local","0","0",$"http://127.0.0.1:{port}/test.wav"});
        using var receiver=new RadioReceiver(game,new[]{station});
        receiver.Position(0,0);
        receiver.Tune(station);
        using var client=listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        using var stream=client.GetStream();
        stream.WriteTimeout=5000;
        stream.ReadTimeout=5000;
        using var request=new StreamReader(stream,Encoding.ASCII,false,1024,true);
        while(!string.IsNullOrEmpty(request.ReadLine())) {}
        using var writer=new BinaryWriter(stream,Encoding.ASCII,true);
        const int length=22050*4*3;
        writer.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\nContent-Length: {length+44}\r\nConnection: close\r\n\r\n"));
        writer.Write("RIFF"u8); writer.Write(length+36); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)2);
        writer.Write(22050); writer.Write(22050*4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(length);
        var pcm=new byte[length];
        for(int i=0;i<length;i+=4) { pcm[i+1]=32; pcm[i+3]=224; }
        writer.Write(pcm); writer.Flush();
        Check(SpinWait.SpinUntil(()=>receiver.Status.Contains("уверенный сигнал"),5000),"local radio decoder receives PCM");
        var block=new short[1024];
        bool audible=false;
        for(int i=0;i<40;i++) {
            Array.Clear(block);
            receiver.Mix(block,false,false);
            if(block[^2]>1000 && block[^1]<-1000) { audible=true; break; }
        }
        Check(audible,"decoded channels retain polarity");
        Array.Clear(block);
        receiver.Mix(block,false,false,paused:true);
        Check(block[^2]>0 && block[^1]<0,"menu pause keeps playing stereo radio");
        Array.Clear(block);
        receiver.Mix(block,false,true);
        Check(block.All(s=>s==0),"muting suppresses radio immediately");
        using(receiver.LeaveVehicle()) {
            Array.Clear(block);
            receiver.Mix(block,false,false);
            Check(block.All(s=>s==0) && receiver.TakeNotice()==null,"leaving silences buffered audio and tuning noise");
        }
        receiver.Position(0,0);
        using var resumed=listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Check(receiver.Selected==station && receiver.Status.Contains("подключение"),"return reconnects to live station");
        using(receiver.LeaveVehicle()) {
            Check(receiver.Status=="Радио выключено" && receiver.TakeNotice()==null,"departure while connecting");
        }
        receiver.Stop();
        Array.Clear(block);
        receiver.Mix(block,false,false);
        Check(block.All(s=>s==0) && receiver.TakeNotice()==null,"stop silences pending data without a failure notice");
        Console.WriteLine("PASS local HTTP radio decoder, stereo channels and shutdown.");
    }
}
