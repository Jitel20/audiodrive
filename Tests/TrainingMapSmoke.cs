using System;
using System.Linq;
using AudioDrive;

static class TrainingMapSmoke {
    static void Check(bool ok,string what) { if(!ok) throw new Exception(what); }
    public static void Run(string file) {
        var map=Training.BuildMap(file,_=>{});
        Check(map.Location==null,"no geographic coordinates for a synthetic map");
        var english=GameLanguage.Code==GameLanguage.English;
        var connector=InterfaceText.Translate("Связующий проезд");
        if(english) {
            foreach(var spot in map.AllLandmarks.Concat(map.AllAddresses).Concat(map.Junctions)) {
                LocalizationSmoke.English(spot.Name,spot.Street,spot.Address,spot.ExitSign);
                foreach(var road in spot.Roads) {
                    LocalizationSmoke.English(road.Name,road.Features?.Sign);
                    LocalizationSmoke.English(road.Features?.Destination);
                }
            }
        }
        var starts=Training.CoursePoints(map,true).ToArray();
        var markers=Training.CoursePoints(map,false).ToArray();
        Check(starts.Length==6 && markers.Length==12,"one pair of waypoints per course");
        Check(map.Addresses.Any(p=>p.Address==(english ? "1 Finish Street" : "Финишная улица 1")) &&
            map.Addresses.Any(p=>p.Address.Contains(english ? "10 Central Street" : "Центральная улица 10")),"original addresses");
        Check(map.Places.Any(p=>p.Voice==PlaceVoice.Church && p.X>4500),"audio landmarks moved with their course");
        Check(map.Acoustics.Here(4700,800,false)==Surrounding.Woodland,"acoustic zones moved with their course");

        foreach(var from in starts) {
            var start=RoutePlan.StartAt(map,from);
            Check(start!=null && start.Item1.Name!=connector,"start snaps inside "+from.Name);
            Check(RoutePlan.SearchStart(map,from.Name).Contains(from),"search finds "+from.Name);
            foreach(var to in markers)
                Check(RoutePlan.Build(map,start.Item1,start.Item2,to)!=null,"connected route from "+from.Name+" to "+to.Name);
            var finish=markers.Single(p=>Training.CourseId(p)==Training.CourseId(from).Replace("старт","финиш"));
            var drive=new Drive(map);
            drive.SetStart(start.Item1,start.Item2);
            var route=RoutePlan.Build(map,drive.Lane,drive.Offset,finish,drive.Turns,drive.PhysicalLane);
            Check(route!=null && route.Roads.All(r=>r.Name!=connector),"end-to-end route stays inside "+from.Name);
            drive.SetRoute(route);
            Check(drive.EnableAutopilot()==null,"autopilot starts "+from.Name);
            for(int i=0;i<18000 && drive.AutopilotActive;i++) drive.Tick(.03,false,false,false);
            Console.WriteLine("{0}: {1} at {2} {3:F1} m",from.Name,drive.AutopilotNotice,drive.Lane.Name,drive.Travel);
            if(english) LocalizationSmoke.English(drive.AutopilotNotice,drive.Guidance(),
                InterfaceText.Translate(drive.AutopilotNotice+" "+drive.Guidance()));
            Check(drive.Arrived,"autopilot reaches "+finish.Name);
        }
        var city = RoutePlan.StartAt(map, starts.Single(p => Training.CourseId(p) == "Учебный район, старт"));
        var trip = new Drive(map);
        trip.SetStart(city.Item1, city.Item2);
        foreach (string target in new[] { "Дорога с препятствиями, финиш", "Тренировка круиза, финиш" }) {
            var destination = markers.Single(p => Training.CourseId(p) == target);
            var route = RoutePlan.Build(map, trip.Lane, trip.Offset, destination, trip.Turns, trip.PhysicalLane);
            Check(route != null && route.Roads.Any(r => r.Name == connector), "route crosses districts to " + target);
            double travel = trip.Travel;
            double fuel = trip.FuelLiters;
            trip.SetRoute(route);
            Check(trip.EnableAutopilot() == null, "autopilot starts cross-district leg");
            for (int i = 0; i < 18000 && trip.AutopilotActive; i++) trip.Tick(.03, false, false, false);
            Check(trip.Arrived && trip.Travel > travel && trip.FuelLiters < fuel, "same car reaches " + target);
        }
        var learner=new Drive(map,engineRunning:false);
        learner.SetStart(city.Item1,city.Item2);
        var lesson=new TrainingJourney(map);
        lesson.RequestPrompt();
        Check(!lesson.TakePrompt(false,0) && !lesson.TakePrompt(true,1000) && !lesson.TakePrompt(true,1200),"wait for stable focus");
        lesson.ResetFocus();
        Check(!lesson.TakePrompt(true,1900) && lesson.TakePrompt(true,2500) && !lesson.TakePrompt(true,3500),"one prompt after refocusing");
        Check(lesson.Prompt(learner).Contains("Ctrl+N"),"explain how to repeat assignments");
        if(english) LocalizationSmoke.English(lesson.Prompt(learner));
        Check(lesson.Advance(learner)==null,"lesson waits for engine and belt");
        learner.ToggleSeatBelt();
        learner.ToggleIgnition();
        for(int i=0;i<300;i++) learner.Tick(.03,false,false,false);
        Check(lesson.Advance(learner)!=null,"lesson advances after starting and fastening");
        learner.Speed=6;
        Check(lesson.Advance(learner)==null,"lesson waits for braking");
        learner.Speed=0;
        Check(lesson.Advance(learner)!=null && learner.Route!=null,"lesson starts first route after stopping");
        Check(!lesson.IdleReminder(true,0) && !lesson.IdleReminder(false,85000) && !lesson.IdleReminder(true,91000) &&
              lesson.IdleReminder(true,181000) && !lesson.IdleReminder(true,281000),"one idle reminder per stage after a real stop");
        Check(lesson.Prompt(learner).Contains("F8") && lesson.Prompt(learner).Contains("F10"),"navigation shortcuts");
        learner.SetRoute(null);
        Check(lesson.Prompt(learner).Contains("Ctrl+N"),"failed routes offer recovery");
        lesson.RestoreRoute(learner);
        Check(lesson.IsAssignment(learner.Route),"recover lost route");
        var replanned=RoutePlan.Build(map,learner.Lane,learner.Offset,learner.Route.Address,learner.Turns,learner.PhysicalLane);
        learner.SetRoute(replanned);
        for(int i=0;i<11;i++) {
            var prompt=lesson.Prompt(learner);
            if(english) LocalizationSmoke.English(prompt);
            Check(prompt.EndsWith(learner.Guidance()) && !prompt.Contains("You have arrived") && !prompt.Contains("Вы прибыли"),"new leg includes directions "+i);
            if(i==1) {
                Check(prompt.Contains("Shift+U") && learner.TurnAround(),"turn around for Training Avenue");
                Check(!learner.Guidance().Contains("Shift+U") && !learner.OffRoute,"directions after U-turn");
            }
            Check(learner.EnableAutopilot()==null,"guided leg can be driven "+i);
            for(int tick=0;tick<30000 && learner.AutopilotActive;tick++) learner.Tick(.03,false,false,false);
            Check(learner.Arrived,"guided leg reaches destination "+i);
            Check(lesson.IsAssignment(learner.Route),"recognize checkpoint even after replanning");
            Check(lesson.Advance(learner)!=null,"guided lesson advances "+i);
        }
        Check(lesson.Instruction.Contains("Обучение завершено") && learner.Route==null,"guided training concludes on same map");
        Check(!lesson.IsAssignment(replanned) && lesson.Advance(learner)==null,"ordinary arrival after training");
        Console.WriteLine("PASS unified training map, 72 routes, six courses, and a continuous drive across three districts.");
    }
}

