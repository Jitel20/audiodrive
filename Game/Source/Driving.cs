using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    enum IgnitionResult { Starting, Stopped, Wait, Moving, NoFuel }

    sealed class VehicleProfile {
        public static readonly VehicleProfile Granta=new VehicleProfile(
            "LADA Granta, седан","1,6 л, 8 клапанов, 90 л. с., 143 Н·м","5-ступенчатая механическая",
            179,50,6.8,11.2,2.476,2.84,63);

        public readonly string Name,Engine,Transmission;
        public readonly FuelKind RequiredFuel;
        public readonly double MaxSpeedKph,TankLiters,CombinedConsumption,ZeroToHundred,Wheelbase;
        readonly double launchAcceleration,powerPerMass;
        VehicleProfile(string name,string engine,string transmission,double maxSpeedKph,double tankLiters,
            double combinedConsumption,double zeroToHundred,double wheelbase,double launchAcceleration,double powerPerMass,FuelKind requiredFuel=FuelKind.AI92) {
            RequiredFuel=requiredFuel; Name=name; Engine=engine; Transmission=transmission; MaxSpeedKph=maxSpeedKph; TankLiters=tankLiters;
            CombinedConsumption=combinedConsumption; ZeroToHundred=zeroToHundred; Wheelbase=wheelbase;
            this.launchAcceleration=launchAcceleration; this.powerPerMass=powerPerMass;
        }
        public double MaxSpeed { get { return MaxSpeedKph/3.6; } }
        public double Traction(double speed) {
            return Math.Min(launchAcceleration,powerPerMass/Math.Max(1,speed));
        }
    }
    sealed partial class Drive {
        const double CrankingTime=1.35;
        public readonly VehicleProfile Vehicle;
        internal DriverProfile SkillDriver;
        double fuelLiters;
        public double FuelUsed { get; private set; }
        public double FuelLiters { get { return fuelLiters; } }
        public bool OutOfFuel { get { return FuelLiters<=0; } }
        double cranking;
        double unbeltedDrivingTime;
        internal bool SeatBeltFastened { get; private set; }
        internal readonly List<ItemKind> Accessories=new List<ItemKind>();
        internal void ToggleSeatBelt() {
            if(!SeatBeltFastened && Accessories.Contains(ItemKind.BeltPlug)) return;
            SeatBeltFastened=!SeatBeltFastened;
            unbeltedDrivingTime=0;
        }
        internal bool SeatBeltReminder(double seconds) {
            if(SeatBeltFastened || Accessories.Contains(ItemKind.BeltPlug) || Speed<=0.1) return false;
            unbeltedDrivingTime+=seconds;
            if(unbeltedDrivingTime+1e-9<60) return false;
            unbeltedDrivingTime=Math.Max(0,unbeltedDrivingTime-60);
            return true;
        }

        internal bool CanRefuel { get { return Speed<=0.1 && FuelLiters<Vehicle.TankLiters-0.001; } }
        internal bool Refuel() { return AddFuel(Vehicle.RequiredFuel,Vehicle.TankLiters-FuelLiters); }
        internal bool AddFuel(FuelKind kind,double liters) {
            if(!CanRefuel || !FuelPrices.Compatible(Vehicle.RequiredFuel,kind) ||
                double.IsNaN(liters) || double.IsInfinity(liters) || liters<=0 || liters>Vehicle.TankLiters-FuelLiters+1e-8) return false;
            fuelLiters=Math.Min(Vehicle.TankLiters,fuelLiters+liters);
            return true;
        }
        void StopEngine() {
            EngineRunning=false;
            accelerator=0;
            CancelCruise();
            StopAutopilot();
        }
        public bool EngineRunning { get; private set; }
        public bool EngineStarting { get { return cranking>0; } }
        public IgnitionResult ToggleIgnition() {
            if(EngineStarting) return IgnitionResult.Wait;
            if(Speed>0.1) return IgnitionResult.Moving;
            if(EngineRunning) {
                StopEngine();
                return IgnitionResult.Stopped;
            }
            if(OutOfFuel) return IgnitionResult.NoFuel;
            cranking=CrankingTime;
            return IgnitionResult.Starting;
        }
        public bool WindowsOpen;
        public Spot From;
        public Road Lane;
        public double Offset, Speed, Travel, Lateral;
        public bool Reverse, Blocked, Edge, WaitingForTurn;
        public int Crossings;
        public readonly List<RoadContact> Contacts=new List<RoadContact>(4);
        public readonly RoadControlRun RoadControls=new RoadControlRun();
        readonly BarrierMap barriers;
        public double RoadStation { get; private set; }
        public bool BarrierContact { get; private set; }
        public bool MarkedCrossing { get; private set; }
        bool crossingPainted;
        public TurnState Turns { get; private set; }
        public double Grade { get { return Lane.Features==null ? 0 : Lane.Features.Grade*(Reverse ? -1 : 1); } }
        public double Roughness { get { return Lane.Features==null ? 0 : Lane.Features.Roughness; } }
        readonly Dictionary<RoadImpact,double> lastContact=new Dictionary<RoadImpact,double>();
        readonly Queue<Tuple<RoadImpact,double>> rearAxle=new Queue<Tuple<RoadImpact,double>>();
        bool previousReverse;
        void BeginContacts() {
            Contacts.Clear();
            if(Reverse!=previousReverse) rearAxle.Clear();
            previousReverse=Reverse;
        }
        void EmitRearContacts() {
            while(rearAxle.Count>0 && rearAxle.Peek().Item2<=Travel) {
                var axle=rearAxle.Dequeue();
                Contacts.Add(new RoadContact(axle.Item1,Speed,true));
            }
        }
        static readonly RoadImpact[] contactTypes=(RoadImpact[])Enum.GetValues(typeof(RoadImpact));
        void Contact(RoadImpact combined) {
            if(combined==RoadImpact.None || Speed<0.35) return;
            foreach(var type in contactTypes) {
                if(type==RoadImpact.None || (combined&type)==0) continue;
                double previous;
                if(lastContact.TryGetValue(type,out previous) && Travel-previous<2.25) continue;
                lastContact[type]=Travel;
                Contacts.Add(new RoadContact(type,Speed));
                if(type!=RoadImpact.Ford) rearAxle.Enqueue(Tuple.Create(type,Travel+Vehicle.Wheelbase));
            }
            double comfortable=RoadTags.ComfortSpeed(combined);
            if(Speed>comfortable) Speed=Math.Max(comfortable,Speed*0.91);
        }
        double wheel, heading, accelerator, brakePressure, lateralSpeed, cornerSlip, slipDirection;
        int selectedLane, requestedLane, branchSide;



        public int SteeringRejected { get; private set; }
        Road branchApproach, branchExit, confirmedApproach, confirmedExit;
        double confirmationTime;
        public int LaneCrossed { get; private set; }
        public int LaneLimit { get; private set; }
        static int EstimatedSide(Road road) {
            if(road.Rules.Total>0 || road.Features==null) return 0;
            if(road.Features.UnmarkedSide!=0) return road.Features.UnmarkedSide;
            return road.Features.Divider==RoadDivider.Physical && road.Back.Allowed ? road.TrafficSide : 0;
        }
        static double EstimatedHomeOffset(Road road) { return EstimatedSide(road)*Math.Min(1.6,road.HalfWidth*0.46); }
        public bool EstimatedFlow { get { return EstimatedSide(Lane)!=0; } }
        public LaneFlow CurrentFlow {
            get {
                int side=EstimatedSide(Lane);
                if(side==0) return Lane.Rules.FlowAt(PhysicalLane);
                double position=side*Lateral;
                return Math.Abs(position)<0.34 ? LaneFlow.Unknown : position>0 ? LaneFlow.WithTraffic : LaneFlow.Oncoming;
            }
        }
        public int ReturnDirection { get { return EstimatedFlow ? EstimatedSide(Lane) : Lane.Rules.ReturnDirection(PhysicalLane); } }
        public int BranchSelected { get; private set; }
        public int CurveWarning { get; private set; }
        public double TireSlip { get { return Math.Min(1,cornerSlip); } }
        public double LanePosition {
            get {
                int lane=PhysicalLane;
                if(lane<=0 || Speed<0.25) return 0;
                double center=Lane.Rules.Center(lane,Lane.HalfWidth);
                double offset=Lateral-center;
                int side=Math.Sign(offset);
                double radius=Lane.HalfWidth/Lane.Rules.Total;
                if(side!=0 && Lane.Rules.CarriagewayLane(lane+side)==lane)
                    radius=Math.Max(0.1,Math.Min(radius,UsableHalfWidth(Lane)-side*center));
                return Math.Max(-1,Math.Min(1,offset/radius));
            }
        }
        public double LaneLine {
            get {
                int lane=PhysicalLane;
                if(Reverse || lane<=0 || Speed<0.6) return 0;
                var rules=Lane.Rules;
                double width=Lane.HalfWidth*2/rules.Total;
                double relative=Lateral-rules.Center(lane,Lane.HalfWidth);
                int side=Math.Sign(relative);
                if(side==0 || rules.CarriagewayLane(lane+side)==lane || Lane.Features==null ||
                    !(Lane.Features.HasMarkings || Lane.Features.Change!=null ||
                    CrossesCenter(Lane,Lateral,rules.Center(lane+side,Lane.HalfWidth)) &&
                    (Lane.Features.Divider==RoadDivider.Dashed || Lane.Features.Divider==RoadDivider.Solid))) return 0;
                return side*Math.Max(0,1-(width*0.5-Math.Abs(relative))/Math.Min(0.72,width*0.31));
            }
        }
        public bool ChangingLane { get { return requestedLane>0; } }
        public bool CruiseActive { get; private set; }
        public bool CruiseLowered { get; private set; }
        public bool CruiseAccelerating { get; private set; }
        public double CruiseTarget { get; private set; }
        public int PhysicalLane { get { return Math.Abs(ShoulderMix)>0.56 ? 0 : alignmentPending>0 && requestedLane==0 && selectedLane>0 ?
            selectedLane : Lane.Rules.LaneAt(Lateral,Lane.HalfWidth); } }
        public SpeedRule SpeedLimit { get { return Lane.Rules.LimitAt(PhysicalLane); } }
        public double CruiseCeiling { get { return Math.Min(Vehicle.MaxSpeedKph,SpeedLimit.Kph); } }
        public bool ToggleCruise() {
            if(CruiseActive) { CancelCruise(); return false; }
            if(!EngineRunning || Reverse || Speed<1 || Arrived || WaitingForTurn || CurrentFlow==LaneFlow.Oncoming) return false;
            CruiseActive=true;
            CruiseTarget=Math.Min(CruiseCeiling,Math.Round(Speed*3.6,1));
            return true;
        }
        public void AdjustCruise(double change) {
            if(!CruiseActive) return;
            CruiseTarget=Math.Min(CruiseCeiling,Math.Max(3,CruiseTarget+change));
        }
        public void CancelCruise() { CruiseActive=false; CruiseAccelerating=false; }
        void BoundCruise() {
            if(CruiseActive && CruiseTarget>CruiseCeiling) {
                CruiseTarget=CruiseCeiling;
                CruiseLowered=true;
            }
        }
        double PreviewCruise() {
            double target=CruiseTarget/3.6;
            Road segment=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset,alignment=Lateral;
            double lookahead=Math.Max(160,Speed*Speed/7+Speed*0.9+2);
            for(int i=0;i<72 && distance<lookahead;i++) {
                var next=Choose(segment,Choices(segment,turns));
                if(next==null) break;
                turns=turns.Advance(segment,next);
                if(segment.Rules.Total<=0 || next.Rules.Total<=0)
                    alignment*=Math.Cos(Angle(next.Angle-segment.Angle));
                double capacity=UsableHalfWidth(next);
                alignment=Math.Max(-capacity,Math.Min(capacity,alignment));
                int lane=next.Rules.LaneAt(alignment,next.HalfWidth);
                double limit=next.Rules.LimitAt(lane).Kph/3.6;
                double brakingDistance=Math.Max(0,distance-Speed*0.9-2);
                target=Math.Min(target,Math.Sqrt(limit*limit+7*brakingDistance));
                distance+=next.Length;
                segment=next;
            }
            return target;
        }
        public RoutePlan Route { get; private set; }
        public int RouteIndex { get; private set; }
        public bool Arrived { get; private set; }
        public bool OffRoute { get; private set; }
        public double X { get { return RidingFerry!=null ? FerryPosition.X : From.X+(Lane.To.X-From.X)*Offset/Lane.Length+Math.Cos(Lane.Angle)*(Lateral+Lane.Axis(Offset)); } }
        public double Y { get { return RidingFerry!=null ? FerryPosition.Y : From.Y+(Lane.To.Y-From.Y)*Offset/Lane.Length-Math.Sin(Lane.Angle)*(Lateral+Lane.Axis(Offset)); } }
        public double Heading { get { return heading; } }

        public Drive(World world,bool engineRunning=true,VehicleProfile vehicle=null) {
            Vehicle=vehicle??VehicleProfile.Granta;
            fuelLiters=Vehicle.TankLiters;
            EngineRunning=engineRunning;
            barriers=world.Barriers;
            hasTolls=world.HasTolls;
            hasAdvisories=world.HasAdvisories;
            var first=world.Start.Roads.FirstOrDefault(r=>r.Allowed && r.Ferry==null) ??
                world.Junctions.SelectMany(p=>p.Roads).FirstOrDefault(r=>r.Allowed && r.Ferry==null);
            if(first==null) throw new InvalidOperationException("На карте нет доступных для движения дорог.");
            SetStart(first,0);
        }
        public void SetStart(Road road,double offset) {
            Lane=road; From=road.Back.To; Offset=Math.Max(0,Math.Min(road.Length,offset)); heading=road.Angle;
            Turns=TurnState.Empty;
            selectedLane=Lane.Rules.DrivingLane(Lane.Rules.FirstLane>0 ?
                (Lane.Rules.FirstLane==1 && Lane.Rules.LastLane<Lane.Rules.Total ? Lane.Rules.FirstLane : Lane.Rules.LastLane)
                : Lane.Rules.LaneAt(0,Lane.HalfWidth));
            selectedLane=StartingLane(Lane,selectedLane);
            Lateral=selectedLane>0 ? Lane.Rules.Center(selectedLane,Lane.HalfWidth) : EstimatedHomeOffset(Lane);
            requestedLane=branchSide=0; branchApproach=branchExit=null;

            confirmedApproach=confirmedExit=null; confirmationTime=0;
            RoadStation=0;
            ResetSpecialLanes();
            ResetRoadGeometry();
            ResetAccess();
            wheel=lateralSpeed=cornerSlip=0;
        }
        static int StartingLane(Road road,int preferred) {
            if(preferred<=0) return preferred;
            int best=preferred,bestPenalty=int.MaxValue;
            for(int lane=road.Rules.DrivingFirstLane;lane<=road.Rules.LastLane;lane++) {
                if(UseAt(road,lane)!=LaneUse.General) continue;
                bool turnOnly=road.Features!=null &&
                    road.Features.LaneAllows(0,lane,road.Rules.FirstLane,road.Rules.Toward)==false;
                int penalty=Math.Abs(lane-preferred)+(turnOnly ? road.Rules.Total : 0);
                if(penalty<bestPenalty) { best=lane; bestPenalty=penalty; }
            }
            return best;
        }
        public static double Angle(double value) { return Math.Atan2(Math.Sin(value),Math.Cos(value)); }
        public List<Road> Choices(Road incoming) {
            var current=Lane;
            var turns=Turns;
            for(int i=0;current!=incoming && i<100;i++) {
                var alternatives=Choices(current,turns);
                if(alternatives.Count!=1) break;
                var next=alternatives[0];
                turns=turns.Advance(current,next);
                current=next;
            }
            return Choices(incoming,incoming==current ? turns : TurnState.Empty);
        }
        List<Road> Choices(Road incoming,TurnState turns) {
            return ServiceExits(incoming.To).Where(r=>r!=incoming.Back && RoadLinks.Legal(incoming,r) && turns.Advance(incoming,r)!=null)
                .OrderBy(r=>Angle(r.Angle-incoming.Angle)).ToList();
        }
        public void SetRoute(RoutePlan plan) {
            StopAutopilot();
            Route=plan; Arrived=false; OffRoute=false;
            RouteIndex=plan!=null && plan.Roads[0]!=Lane ? -1 : 0;
            exitSeries=null; exitScanDelay=0;
            UpdateExitSeries(0);
        }
        static Road Continuation(Road incoming,IEnumerable<Road> candidates) {
            if(IsRoundabout(incoming)) {
                var circle=candidates.FirstOrDefault(IsRoundabout);
                if(circle!=null) return circle;
            }
            var ordered=candidates.OrderBy(r=>Math.Abs(Angle(r.Angle-incoming.Angle))).ToArray();
            var sameWay=ordered.FirstOrDefault(r=>incoming.WayId!=0 && r.WayId==incoming.WayId &&
                Math.Abs(Angle(r.Angle-incoming.Angle))<=Math.PI/3);
            if(sameWay!=null) return sameWay;
            var sameStreet=ordered.Where(r=>incoming.Name==r.Name && !string.IsNullOrEmpty(r.Name) &&
                r.Name!="Безымянная дорога" && (r.Features==null || !r.Features.Exit) &&
                Math.Abs(Angle(r.Angle-incoming.Angle))<=Math.PI/4).Take(2).ToArray();
            if(sameStreet.Length==1) return sameStreet[0];
            return ordered.FirstOrDefault(r=>Math.Abs(Angle(r.Angle-incoming.Angle))<=0.28);
        }
        static bool IsRoundabout(Road road) { return road.Features!=null && road.Features.Roundabout; }
        public static int BranchSide(Road incoming,Road outgoing) {
            var candidates=incoming.To.Roads.Where(r=>r!=incoming.Back && RoadLinks.Legal(incoming,r));
            return BranchSide(incoming,outgoing,Continuation(incoming,candidates));
        }
        static int BranchSide(Road incoming,Road outgoing,Road forward) {
            if(outgoing==forward) return 0;
            double delta=Angle(outgoing.Angle-incoming.Angle);
            if(Math.Abs(delta)>0.28 || forward==null) return Math.Sign(delta);
            return Math.Sign(Angle(outgoing.Angle-forward.Angle));
        }
        static double UsableHalfWidth(Road road) {
            double laneWidth=road.Rules.Total<=0 ? 3.25 : 2*road.HalfWidth/road.Rules.Total;
            return Math.Max(0.7,road.HalfWidth-Math.Min(0.75,laneWidth*0.28));
        }
        public int RoadPosition {
            get {
                double threshold=UsableHalfWidth(Lane)*0.37;
                double offset=Lateral-EstimatedHomeOffset(Lane);
                return offset< -threshold ? -1 : offset>threshold ? 1 : 0;
            }
        }
        public IEnumerable<Road> JunctionExits(Road incoming,int side) {
            return Choices(incoming).Where(exit=>BranchSide(incoming,exit)==side);
        }
        internal string TurnPrompt() {
            if(SharedTurn) return "Общая полоса только для поворота. Выберите разрешённый поворот или вернитесь в попутный ряд.";
            var choices=Choices(Lane);
            var forward=Continuation(Lane,choices);
            var sides=choices.Select(road=>BranchSide(Lane,road,forward)).Distinct()
                .Where(side=>side!=0 && InExitLane(side) && CanUseTurn(Lane,side)).ToArray();
            if(sides.Length==0) return "Из этой полосы продолжить движение нельзя. Перестройтесь в разрешённую полосу.";
            if(sides.Length==2) return "Впереди нужно повернуть. Выберите поворот стрелкой влево или вправо.";
            return sides[0]<0 ? "Впереди поворот налево. Нажмите стрелку влево." : "Впереди поворот направо. Нажмите стрелку вправо.";
        }
        public Road IntendedBranch(Road incoming) { return Choose(incoming,Choices(incoming)); }
        internal bool TimeNeedsDriver(bool lookAhead) {
            if(AutopilotActive) return false;
            double approach=Math.Max(18,Speed*2.5+Speed*Speed/9);
            if(WaitingForTurn || gateDistance<=approach || RoadControls.Blocking && RoadControls.Distance<=approach) return true;
            if(!lookAhead || Reverse) return false;
            var next=NextJunction();
            var choices=next.Item2<=approach ? Choices(next.Item1) : null;
            return choices!=null && choices.Count>1 && Choose(next.Item1,choices)==null;
        }
        Road Choose(Road incoming,List<Road> choices) {
            if(AutopilotActive && RouteIndex>=0 && !Reverse) return AutopilotChoice(incoming,choices);
            if(incoming==Lane && incoming.Connections!=null)
                choices=choices.Where(next=>{
                    var connection=LaneConnections.Between(incoming,next);
                    return connection==null || connection.Carry(incoming,next,PhysicalLane).HasValue;
                }).ToList();
            if(incoming==Lane && SharedTurn && choices.Count>0) {
                var straight=Continuation(incoming,choices);
                if(choices.Count==1 && straight!=null && (SpecialRoad.SameCorridor(incoming,straight) ||
                    straight.Features!=null && straight.Features.SharedTurnOnly && straight.Rules.Shared>0)) return straight;
                var turns=choices.Where(r=>incoming.Features.SharedAllows(BranchSide(incoming,r,straight))).ToArray();
                if(branchApproach==incoming && turns.Contains(branchExit)) return branchExit;
                return turns.Length==1 ? turns[0] : null;
            }
            if(choices.Count<2) return choices.FirstOrDefault();
            if(branchApproach==incoming && choices.Contains(branchExit) && CanUseTurn(incoming,branchSide))
                return branchExit;
            var continuation=Continuation(incoming,choices);
            if(incoming.Features!=null && incoming.Rules.FirstLane>0) {
                int lane=incoming.Rules.LaneAt(Lateral,incoming.HalfWidth);
                var marked=choices.Where(r=>incoming.Features.LaneAllows(BranchSide(incoming,r,continuation),lane,
                    incoming.Rules.FirstLane,incoming.Rules.Toward)==true).ToArray();
                if(marked.Length==1) return marked[0];
            }
            int side=branchApproach==incoming ? branchSide : incoming.Rules.Total>0 ? 0 : RoadPosition;
            if(side==0) return continuation;
            var sideRoads=choices.Where(r=>BranchSide(incoming,r,continuation)==side)
                .OrderBy(r=>Math.Abs(Angle(r.Angle-incoming.Angle))).ToArray();
            if(sideRoads.Length==0) return continuation;
            double fraction=Math.Abs(Lateral-EstimatedHomeOffset(Lane))/UsableHalfWidth(Lane);
            int index=Math.Min(sideRoads.Length-1,(int)((fraction-0.37)/0.63*sideRoads.Length));
            return sideRoads[Math.Max(0,index)];
        }
        public Tuple<Road,double> NextJunction() {
            Road road=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            if(Reverse) return Tuple.Create(Lane.Back,Offset);
            for(int i=0;i<100 && distance<=400;i++) {
                var choices=Choices(road,turns);
                if(choices.Count!=1 || HasRestrictedTurn(road,choices.Count) ||
                    SpecialRoad.FindMedian(road,choices[0],turns)!=null) break;
                turns=turns.Advance(road,choices[0]);
                road=choices[0]; distance+=road.Length;
            }
            return Tuple.Create(road,distance);
        }
        internal string NamedJunction(Func<Road,bool> named) {
            const int range=1000;
            if(Reverse) return "Для поиска перекрёстка включите переднюю передачу.";
            var road=Lane;
            var turns=Turns;
            var visited=new HashSet<Road>();
            double distance=road.Length-Offset;
            while(distance<=range && visited.Add(road)) {
                var choices=Choices(road,turns);
                if(choices.Count>1) {
                    var forward=Continuation(road,choices);
                    var names=choices.Where(exit=>named(exit) && (exit!=forward ||
                        !string.Equals(road.Name,exit.Name,StringComparison.OrdinalIgnoreCase)))
                        .GroupBy(exit=>BranchSide(road,exit,forward))
                        .Select(group=>(group.Key<0?GameLanguage.Text("Налево","Left"):
                            group.Key>0?GameLanguage.Text("Направо","Right"):GameLanguage.Text("Прямо","Straight ahead"))+
                            " — "+string.Join(", ",group.Select(exit=>exit.Name).Distinct())).ToArray();
                    if(names.Length>0) return GameLanguage.Text($"Перекрёсток через {Math.Round(distance)} м. ",
                        $"Intersection in {GameLanguage.Meters(distance)}. ",$"Skrzyżowanie za {GameLanguage.Meters(distance)}. ")+string.Join(". ",names)+".";
                }
                var next=choices.Count==1?choices[0]:Choose(road,choices)??Continuation(road,choices);
                if(next==null) break;
                turns=turns.Advance(road,next);
                road=next;
                distance+=road.Length;
            }
            return "В ближайшем километре по ходу движения перекрёсток с именованной дорогой не найден.";
        }
        public static bool HasRestrictedTurn(Road incoming,int allowed) {
            return incoming.To.Roads.Count(r=>r.Allowed && r!=incoming.Back && RoadLinks.Connects(incoming,r))>allowed;
        }
        public string Guidance() {
            int index;
            return Guidance(out index,double.PositiveInfinity);
        }
        internal string Guidance(out int index,double range) {
            index=-1;
            if(Route==null) return GameLanguage.Text("Маршрут не задан. Откройте «Навигатор» в меню поездки.","No route set. Open Navigation from the drive menu.");
            if(Arrived) return Route.ApproachNote=="" ? GameLanguage.Text("Вы прибыли.","You have arrived.") :
                GameLanguage.Text("Вы прибыли к месту остановки. ","You have reached the stopping point. ")+Route.ApproachNote;
            if(OffRoute) return GameLanguage.Text("Вы отклонились от маршрута. F10 перестроит маршрут.","You are off route. Press F10 to recalculate.");
            if(Reverse) return GameLanguage.Text("Включите переднюю передачу для движения по маршруту.","Shift into drive to follow the route.");
            if(RouteIndex<0) return GameLanguage.Text("Маршрут начинается в обратном направлении. Остановитесь и развернитесь сочетанием Shift+U.",
                "The route starts in the opposite direction. Stop and press Shift+U to turn around.");
            double distance;
            int side;
            TurnState maneuverTurns;
            index=Maneuver(out distance,out side,out maneuverTurns,range);
            int exitIndex;
            string close=PlannedCloseExit(out exitIndex,range);
            if(close!="" && (index<0 || exitIndex==index)) {
                index=exitIndex;
                return close;
            }
            if(index<0) return GameLanguage.Text($"До цели примерно {Math.Round(distance)} м.",$"About {GameLanguage.Meters(distance)} to your destination.",$"Odległość do celu: {GameLanguage.Meters(distance)}.");
            var from=Route.Roads[index-1]; var to=Route.Roads[index];
            string direction=side<0 ? GameLanguage.Text("поверните налево","turn left") :
                side>0 ? GameLanguage.Text("поверните направо","turn right") : GameLanguage.Text("продолжайте прямо","continue straight");
            var median=MedianFor(from,to);
            if(median!=null && Route.Roads.Skip(index).Take(median.Roads.Length).SequenceEqual(median.Roads))
                direction=GameLanguage.Text("развернитесь","make a U-turn");
            else {
                if(!IsRoundabout(from) && IsRoundabout(to)) {
                    int exit=RoundaboutExit(index,maneuverTurns.Advance(from,to)??TurnState.Empty);
                    direction=exit>0 ? GameLanguage.Text("въезжайте на круг, съезд номер "+exit,$"enter the roundabout and take exit {exit}",$"wjedź na rondo, zjazd numer {exit}") :
                        GameLanguage.Text("въезжайте на круг","enter the roundabout");
                } else if(IsRoundabout(from) && !IsRoundabout(to)) direction=GameLanguage.Text("съезжайте с круга","exit the roundabout");
            }
            string lanes="";
            var connection=LaneConnections.Between(from,to);
            if(connection!=null && from.Rules.Total>0) {
                var suitable=Enumerable.Range(from.Rules.DrivingFirstLane,Math.Max(0,from.Rules.LastLane-from.Rules.DrivingFirstLane+1))
                    .Where(lane=>connection.Carry(from,to,lane).HasValue).ToArray();
                if(suitable.Length>0) lanes=GameLanguage.Text(" Подходящие полосы, счёт слева: "," Suitable lanes, counting from the left: ")+string.Join(", ",suitable)+".";
            }
            return GameLanguage.Text($"Через {Math.Round(distance)} м {direction}.",$"In {GameLanguage.Meters(distance)}, {direction}.",$"Za {GameLanguage.Meters(distance)} {direction}.")+lanes;
        }

        int RoundaboutExit(int start,TurnState turns) {
            int exits=0;
            for(int i=start;i+1<Route.Roads.Length && IsRoundabout(Route.Roads[i]);i++) {
                var road=Route.Roads[i];
                if(Choices(road,turns).Any(r=>!IsRoundabout(r))) exits++;
                if(!IsRoundabout(Route.Roads[i+1])) return exits;
                turns=turns.Advance(road,Route.Roads[i+1])??TurnState.Empty;
            }
            return 0;
        }
        int Maneuver(out double distance,out int side,out TurnState turns,double limit) {
            distance=Route!=null && RouteIndex==Route.Roads.Length-1 ? Math.Max(0,Route.DestinationOffset-Offset) : Lane.Length-Offset;
            side=0;
            turns=Turns;
            if(Route==null || OffRoute || Arrived || RouteIndex<0 || Reverse) return -1;
            for(int i=RouteIndex+1;i<Route.Roads.Length && distance<=limit;i++) {
                var from=Route.Roads[i-1]; var to=Route.Roads[i];
                var options=Choices(from,turns);
                side=BranchSide(from,to,Continuation(from,options));
                if(LaneConnections.Between(from,to)!=null || IsRoundabout(from)!=IsRoundabout(to) || (to.Features!=null && to.Features.Exit && (from.Features==null || !from.Features.Exit))
                    || SpecialRoad.WholeReversible(to) && !SpecialRoad.SameCorridor(from,to)
                    || SpecialRoad.TwoPlusOne(to) && (!SpecialRoad.TwoPlusOne(from) || from.Rules.Toward!=to.Rules.Toward)
                    || (from.WayId!=to.WayId && Math.Abs(Angle(to.Angle-from.Angle))>0.35)
                    || options.Count>1 && (side!=0 || from.Name!=to.Name || (from.Features!=null && from.Features.Turn!=null))) return i;
                turns=turns.Advance(from,to)??TurnState.Empty;
                distance+=i==Route.Roads.Length-1 ? Route.DestinationOffset : to.Length;
            }
            return -1;
        }
        double PreviewRoad(double limit,double grip) {
            Road segment=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            double lookahead=Math.Max(140,Speed*Speed/(6.2*grip)+Speed*0.9);
            double impactLookahead=Math.Max(110,Speed*Speed/7.2);
            for(int i=0;i<72 && distance<lookahead;i++) {
                var next=Choose(segment,Choices(segment,turns));
                if(distance<impactLookahead) {
                    var impact=segment.EndImpact;
                    if(next!=null) impact|=RoadTags.Boundary(segment.Context,next.Context);
                    double comfort=RoadTags.ComfortSpeed(impact);
                    limit=Math.Min(limit,Math.Sqrt(comfort*comfort+7.2*distance));
                }
                if(next==null) break;
                double angle=Angle(next.Angle-segment.Angle);
                if(CurveWarning==0 && Math.Abs(angle)>=0.18 && Speed>=5) {
                    double safe=CornerSpeed(segment,next,Math.Abs(angle),grip);
                    double warn=(Speed*Speed-safe*safe)/(2*3.1*grip)+Speed*0.9;
                    if(Speed>safe+1.1 && distance<=Math.Max(7,warn)) CurveWarning=Math.Sign(angle);
                }
                turns=turns.Advance(segment,next);
                segment=next; distance+=segment.Length;
            }
            return limit;
        }
        double Grip() {
            double baseGrip;
            switch(AudioMix.Classify(Lane.Surface)) {
                case RoadSound.Gravel: baseGrip=0.78; break;
                case RoadSound.Dirt: baseGrip=0.66; break;
                case RoadSound.Paving: case RoadSound.Concrete: baseGrip=0.88; break;
                default: baseGrip=1; break;
            }
            return baseGrip*(1-0.19*Roughness);
        }
        static double CornerSpeed(Road from,Road to,double angle,double grip) {
            double span=Math.Min(22,(from.Length+to.Length)/2);
            double radius=Math.Max(4,span/Math.Max(0.12,2*Math.Sin(angle/2)));
            return Math.Min(27,Math.Sqrt(radius*9.81*grip*0.44));
        }
        static bool CrossesCenter(Road road,double from,double to) {
            double axis=0;
            var rules=road.Rules;
            if(rules.FirstLane>0 && rules.Away>0 && rules.Shared==0) {
                double half=road.HalfWidth/rules.Total;
                axis=rules.FirstLane>1 ? rules.Center(rules.FirstLane,road.HalfWidth)-half :
                    rules.Center(rules.LastLane,road.HalfWidth)+half;
            }
            return from<axis && to>=axis || from>axis && to<=axis;
        }
        double BarrierLimit(double from,double to) {
            if(Math.Abs(to-from)<0.000001) return 1;
            if(Lane.Features!=null && Lane.Features.Divider==RoadDivider.Physical && CrossesCenter(Lane,from,to)) return 0;
            double center=Lane.Axis(Offset);
            double x=From.X+Math.Sin(Lane.Angle)*Offset+Math.Cos(Lane.Angle)*(from+center);
            double y=From.Y+Math.Cos(Lane.Angle)*Offset-Math.Sin(Lane.Angle)*(from+center);
            return barriers.Limit(x,y,Math.Cos(Lane.Angle)*(to-from),-Math.Sin(Lane.Angle)*(to-from),RoadLinks.Level(Lane));
        }
        bool DedicatedTurn(Road approach,int side) {
            List<Road> links;
            return ServiceLinks!=null && ServiceLinks.TryGetValue(approach.To,out links) &&
                links.Any(next=>BranchSide(approach,next)==side && DedicatedEntry(approach,next) &&
                    EntryLane(approach,next)==PhysicalLane);
        }
        bool CanUseTurn(Road approach,int side) {
            if(DedicatedTurn(approach,side))return true;
            if(CurrentFlow==LaneFlow.Oncoming) return false;
            if(approach.Features==null) return true;
            if(approach==Lane && SharedTurn) return approach.Features.SharedAllows(side);
            int lane=approach==Lane ? PhysicalLane : approach.Rules.LaneAt(Lateral,approach.HalfWidth);
            return approach.Features.LaneAllows(side,lane,approach.Rules.FirstLane,approach.Rules.Toward)!=false;
        }
        bool InExitLane(int side) {
            if(DedicatedTurn(Lane,side))return true;
            if(Lane.Features!=null && !SharedTurn) {
                bool? allowed=Lane.Features.LaneAllows(side,PhysicalLane,Lane.Rules.FirstLane,Lane.Rules.Toward);
                if(allowed.HasValue) return allowed.Value;
            }
            return SharedTurn || Lane.Rules.Total<=0 ||
                PhysicalLane==(side<0 ? Lane.Rules.FirstLane : Lane.Rules.LastLane);
        }
        void RequestLaneChange(int side) {
            if(side==0) return;



            if(branchApproach!=null && branchSide==-side) {
                branchApproach=branchExit=null; branchSide=0;
                manualExitSeries=null;
            }
            if(Lane.Rules.Total<=0 || Lane.Rules.FirstLane<=0 && Lane.Back.Allowed && Lane.Rules.Total>1) { SteeringRejected=side; return; }
            int lane=requestedLane>0 ? requestedLane : selectedLane;
            int adjacent=Lane.Rules.CarriagewayLane(lane+side);
            if(adjacent==lane && lane==(side<0 ? 1 : Lane.Rules.Total) && !AutopilotActive && Service==null && AskForShoulder(side)) return;
            if(adjacent==lane || lane<=0 || requestedLane>0 && side!=Math.Sign(selectedLane-requestedLane)) {
                SteeringRejected=side; return;
            }
            var flow=Lane.Rules.FlowAt(lane);
            var targetFlow=Lane.Rules.FlowAt(adjacent);
            double target=Lane.Rules.Center(adjacent,Lane.HalfWidth);
            var features=Lane.Features;
            bool painted=features!=null && (!features.CanChange(PhysicalLane,adjacent,Lane.Rules.FirstLane,Lane.Rules.Toward) ||
                features.Divider==RoadDivider.Solid && CrossesCenter(Lane,Lateral,target));
            if(targetFlow==LaneFlow.Oncoming) { SteeringRejected=side; return; }
            if(AutopilotActive && painted && flow!=LaneFlow.Oncoming) return;
            var use=UseAt(Lane,adjacent);
            if(use!=LaneUse.General && !(Service!=null && use==LaneUse.Bus)) {
                SpecialMessage(GameLanguage.Text("Соседняя ","Adjacent ")+RoadAccess.Label(use)+
                    GameLanguage.Text(". Оставайтесь в попутном ряду.",". Stay in a lane for your direction of travel."));
                SteeringRejected=side; return;
            }
            if(!CanEnterSpecialLane(adjacent)) { SteeringRejected=side; return; }
            if(BarrierLimit(Lateral,target)<1) { SteeringRejected=side; return; }
            crossingPainted=painted;

            requestedLane=adjacent;
            alignmentPending=0;
        }
        void RequestTurn(int side) {
            if(side!=0 && (AutopilotActive || Reverse || OnShoulder || !InExitLane(side) || !CanUseTurn(Lane,side) || !TrySelectBranch(side))) SteeringRejected=side;
        }
        bool TrySelectBranch(int side) {
            var junction=NextJunction();
            if(SelectCloseExit(side)) return true;
            if(junction.Item2>65 || !CanUseTurn(junction.Item1,side)) return false;
            var choices=Choices(junction.Item1);
            var exits=choices.Where(r=>BranchSide(junction.Item1,r)==side)
                .Where(r=>junction.Item1!=Lane || LaneConnections.Between(Lane,r)==null ||
                    LaneConnections.Between(Lane,r).Carry(Lane,r,PhysicalLane).HasValue)
                .OrderBy(r=>Math.Abs(Angle(r.Angle-junction.Item1.Angle))).ToArray();
            if(choices.Count<=1 || exits.Length==0) return false;
            int current=branchApproach==junction.Item1 ? Array.IndexOf(exits,branchExit) : -1;
            branchApproach=junction.Item1; branchSide=side;
            branchExit=exits[(current+1)%exits.Length];
            confirmedApproach=junction.Item1; confirmedExit=branchExit;
            BranchSelected=side;
            ExitNotice=side<0 ? GameLanguage.Text("Выбран поворот налево.","Left turn selected.") :
                GameLanguage.Text("Выбран поворот направо.","Right turn selected.");
            return true;
        }

        static double Approach(double value,double target,double amount) {
            return value+Math.Max(-amount,Math.Min(amount,target-value));
        }
        void ConfirmLaneExit(double dt) {
            confirmationTime-=dt;
            if(confirmationTime>0 || Reverse || Lane.Rules.Total<=0 || Speed<0.35) return;
            confirmationTime=0.18;
            var junction=NextJunction();
            if(junction.Item2>62 || junction.Item1.Features==null || junction.Item1.Features.Turn==null) return;
            var choices=Choices(junction.Item1);
            var exit=Choose(junction.Item1,choices);
            if(choices.Count<=1 || exit==null || confirmedApproach==junction.Item1 && confirmedExit==exit) return;
            confirmedApproach=junction.Item1; confirmedExit=exit;
            int lane=junction.Item1.Rules.LaneAt(Lateral,junction.Item1.HalfWidth);
            int side=BranchSide(junction.Item1,exit);
            if(side!=0 && junction.Item1.Features.LaneAllows(side,lane,junction.Item1.Rules.FirstLane,junction.Item1.Rules.Toward)==true)
                BranchSelected=side;
        }
        void Steer(double dt,int pressed,bool brake,bool handbrake,bool canCreep) {
            int oldLane=PhysicalLane;
            double previous=Lateral;
            double edge=UsableHalfWidth(Lane);
            lastNarrowHalf=PassageHalf();
            edge=Math.Min(edge,Math.Max(0.27,lastNarrowHalf-0.74));
            double edgeLeft,edgeRight;
            PassageEdges(edge,out edgeLeft,out edgeRight);
            if(Math.Abs(edgeLeft-edge)<0.05 && Math.Abs(edgeRight-edge)<0.05) ShoulderBounds(edge,ref edgeLeft,ref edgeRight);
            double slip=-slipDirection*cornerSlip;
            bool returning=shoulderTarget!=0 && pressed== -shoulderTarget;
            bool steeredShoulder=ShoulderSteering(dt,pressed,handbrake);
            if(returning) pressed=0;
            if(steeredShoulder) {
                lateralSpeed=0; wheel=0;
            } else if(Lane.Rules.Total>0) {
                if(requestedLane==0 && alignmentPending<=0 && oldLane>0 && oldLane!=selectedLane)
                    selectedLane=oldLane;
                bool traveling=(Speed>0.25 || canCreep) && !handbrake;
                double halfLane=Lane.HalfWidth/Lane.Rules.Total;
                if(AutopilotActive || requestedLane==0) RequestLaneChange(pressed);
                if(requestedLane>0 && !AutopilotActive) {
                    double center=Lane.Rules.Center(requestedLane,Lane.HalfWidth);
                    if(center< -edgeLeft-0.07 || center>edgeRight+0.07) {
                        SteeringRejected=Math.Sign(center-Lateral);
                        requestedLane=0; selectedLane=oldLane; lateralSpeed=0;
                    }
                }
                if(requestedLane>0 && !CanEnterSpecialLane(requestedLane)) {
                    requestedLane=0; selectedLane=oldLane; lateralSpeed=0;
                }
                int targetLane=requestedLane>0 ? requestedLane : selectedLane;
                double target=Lane.Rules.Center(targetLane,Lane.HalfWidth);
                double steeringSpeed=canCreep ? Math.Max(Speed,3.4) : Speed;
                double capacity=traveling ? Math.Min(2.2,steeringSpeed*0.64+0.18)/(1+steeringSpeed*0.025) : 0;
                double error=target-Lateral;
                double wanted=Math.Max(-capacity,Math.Min(capacity,error*2.9));
                lateralSpeed=Approach(lateralSpeed,wanted,dt*(traveling ? (wanted==0 ? 8 : 4.8) : 9));
                double bias=Math.Max(-1.2,Math.Min(1.2,slip));
                double change=(traveling ? lateralSpeed+bias : 0)*dt;
                if(Math.Abs(bias)<0.10 && Math.Sign(change)==Math.Sign(error) && Math.Abs(change)>Math.Abs(error)) {
                    Lateral=target; lateralSpeed=0;
                } else Lateral+=change;
                int low=Math.Min(selectedLane,targetLane), high=Math.Max(selectedLane,targetLane);
                double left=Lane.Rules.Center(low,Lane.HalfWidth)-halfLane+0.05;
                double right=Lane.Rules.Center(high,Lane.HalfWidth)+halfLane-0.05;
                if(alignmentPending<=0) Lateral=Math.Max(left,Math.Min(right,Lateral));
                else if(traveling) {
                    if(Math.Abs(Lateral-target)<0.19) alignmentPending=0;
                    else alignmentPending=Math.Max(0,alignmentPending-dt);
                }
                if(requestedLane>0 && Math.Abs(Lateral-target)<0.075 && Math.Abs(lateralSpeed)<0.33) {
                    Lateral=target; lateralSpeed=0;
                    selectedLane=requestedLane; requestedLane=0;
                }
                wheel=Approach(wheel,Math.Max(-1,Math.Min(1,lateralSpeed/1.8)),dt*4);
            } else {
                requestedLane=0;
                RequestLaneChange(pressed);
                wheel=Approach(wheel,0,dt*6);
                if(!handbrake) Lateral+=slip*dt;
            }
            Lateral=Math.Max(-edgeLeft,Math.Min(edgeRight,Lateral));
            double barrierLimit=BarrierLimit(previous,Lateral);
            if(barrierLimit<1) {
                Lateral=previous+(Lateral-previous)*barrierLimit;
                BarrierContact=true; requestedLane=0; lateralSpeed=0;
            }
            KeepOwnSide(Lane);
            int current=PhysicalLane;
            if(oldLane>0 && current>0 && current!=oldLane && alignmentPending<=0) {
                LaneCrossed=Math.Sign(current-oldLane);
                if(crossingPainted) { MarkedCrossing=true; crossingPainted=false; }
            }
            if(Lane.Features!=null && Lane.Features.Divider==RoadDivider.Solid && CrossesCenter(Lane,previous,Lateral))
                MarkedCrossing=true;
            double clearanceLeft=Lateral+edgeLeft, clearanceRight=edgeRight-Lateral;
            Edge=Math.Min(clearanceLeft,clearanceRight)<0.08;
            NarrowEdge=lastNarrowHalf<Lane.HalfWidth-0.19 || IsNarrowWay(Lane) || activePassage==Lane ||
                Math.Min(edgeLeft,edgeRight)<edge-0.09 ?
                (clearanceRight<clearanceLeft ? 1 : -1)*Math.Max(0,Math.Min(1,1-Math.Min(clearanceLeft,clearanceRight)/0.87)) : 0;
            cornerSlip=Math.Max(0,cornerSlip-dt*(brake || handbrake ? 1.65 : 0.63));
            ShoulderChanged();
        }
        void CarryAlignment(Road next,double angle) {
            int old=PhysicalLane;
            var nextRules=next.Rules;
            var widening=AddedLanes(Lane,next);
            if(widening!=null) LaneAdded=widening.Left>0 ? (widening.Right>0 ? 2 : -1) : 1;
            double projected=(Lateral+Lane.AxisEnd)*Math.Cos(angle)-next.AxisStart;
            bool sameStrip=Lane.Rules.Total>0 && Lane.Rules.Total==nextRules.Total &&
                Lane.Rules.DrivingFirstLane==nextRules.DrivingFirstLane && Lane.Rules.LastLane==nextRules.LastLane &&
                Lane.Rules.Reversible==nextRules.Reversible &&
                (Lane.WayId==next.WayId || Math.Abs(angle)<=0.28);
            if(AutopilotActive && !sameStrip && widening==null && requestedLane==0 && nextRules.Total>0) {
                int carry=CarriedAutopilotLane(Lane,next,old,angle);
                selectedLane=carry; lateralSpeed=0; alignmentPending=0;
                double center=nextRules.Center(carry,next.HalfWidth);
                double radius=next.HalfWidth/nextRules.Total*0.89;
                Lateral=Math.Max(center-radius,Math.Min(center+radius,projected));
            } else if(widening!=null && Lane.Rules.FlowAt(old)==LaneFlow.WithTraffic) {
                int intent=requestedLane;
                selectedLane=widening.Carry(Lane,next,old);
                requestedLane=intent>0 && Lane.Rules.FlowAt(intent)==LaneFlow.WithTraffic ? widening.Carry(Lane,next,intent) : 0;
                if(requestedLane==selectedLane) requestedLane=0;
                Lateral=projected; alignmentPending=2.6;
            } else if(!sameStrip) {
                double offset=projected;
                int position=nextRules.LaneAt(offset,next.HalfWidth);
                bool continuing=Lane.WayId!=0 && Lane.WayId==next.WayId || Math.Abs(angle)<=0.28;
                if(EstimatedSide(next)!=0 && (!continuing || !EstimatedFlow && PhysicalLane<=0))
                    offset=EstimatedHomeOffset(next);
                selectedLane=continuing && CurrentFlow==LaneFlow.Shared ?
                    nextRules.CarriagewayLane(position) : nextRules.DrivingLane(position);
                requestedLane=0; lateralSpeed=0;
                alignmentPending=0;
                double laneCenter=nextRules.Center(selectedLane,next.HalfWidth);
                double laneRadius=selectedLane>0 ? next.HalfWidth/nextRules.Total*0.89 : next.HalfWidth;
                Lateral=selectedLane>0 ? Math.Max(laneCenter-laneRadius,Math.Min(laneCenter+laneRadius,offset)) : offset;
            } else {
                if(AutopilotActive && old>0) {
                    double oldCenter=Lane.Rules.Center(old,Lane.HalfWidth);
                    projected=nextRules.Center(old,next.HalfWidth)+(Lateral-oldCenter)*next.HalfWidth/Lane.HalfWidth;
                }
                Lateral=projected;
                if(requestedLane>0 && next.Features!=null && !next.Features.CanChange(old,requestedLane,nextRules.FirstLane,nextRules.Toward)) {
                    crossingPainted=true;

                }
            }
            var drop=LaneNarrowing.Drop(Lane,next,0);
            if(drop!=null && Lane.Rules.FlowAt(old)==LaneFlow.WithTraffic) {
                selectedLane=LaneAfterDrop(next,drop.Carry(old)); requestedLane=0;
                if(drop.Ends(old)) LaneCrossed=-drop.Side;
                Lateral=nextRules.Center(selectedLane,next.HalfWidth);
            } else if(widening==null && SpecialRoad.TwoPlusOne(Lane) && SpecialRoad.TwoPlusOne(next) && nextRules.Toward>Lane.Rules.Toward &&
                Lane.Rules.FlowAt(old)==LaneFlow.WithTraffic) {
                bool left=next.TrafficSide<0 || next.TrafficSide==0 && nextRules.FirstLane==1;
                selectedLane=left ? nextRules.FirstLane : nextRules.LastLane;
                requestedLane=0; Lateral=nextRules.Center(selectedLane,next.HalfWidth);
            }
            var connections=LaneConnections.Between(Lane,next);
            int? mapped=connections==null ? null : connections.Carry(Lane,next,old);
            if(mapped.HasValue) {
                selectedLane=mapped.Value; requestedLane=0; lateralSpeed=0; alignmentPending=0;
                Lateral=nextRules.Center(selectedLane,next.HalfWidth);
            }
            double width=UsableHalfWidth(next);
            if(widening==null) Lateral=Math.Max(-width,Math.Min(width,Lateral));
            KeepOwnSide(next);
            if(branchApproach==Lane) { branchApproach=branchExit=null; branchSide=0; }
            if(confirmedApproach==Lane) confirmedApproach=confirmedExit=null;
        }

        void UpdateControls(double dt,bool stopping) {
            Road road=Reverse ? Lane.Back : Lane;
            double distance=Reverse ? Offset : Lane.Length-Offset;
            var turns=Turns;
            for(int i=0;road.Control==null && !Reverse && i<72 && distance<155;i++) {
                var next=Choose(road,Choices(road,turns));
                if(next==null || next==Lane) break;
                turns=turns.Advance(road,next);
                road=next; distance+=road.Length;
            }
            bool inReach=road.Control!=null && distance<155;
            RoadControls.Update(inReach ? road : null,distance,Speed,dt,stopping);
        }
        double ControlSpeedLimit(double grip) {
            var approach=RoadControls.Approach;
            if(approach==null || !RoadControls.Blocks(approach)) return double.PositiveInfinity;
            double line=Math.Min(1.4,approach.Length*0.45);
            return Math.Sqrt(5.2*grip*Math.Max(0,RoadControls.Distance-line-0.14));
        }
        public void Tick(double dt,bool gas,bool brake,bool handbrake,int steerPressed=0,int turnPressed=0) {
            if(TickFerry(dt)) return;
            double runningTime=EngineRunning ? dt : EngineStarting ? Math.Max(0,dt-cranking) : 0;
            if(EngineStarting) {
                cranking=Math.Max(0,cranking-dt);
                if(!EngineStarting) EngineRunning=true;
            }
            PrepareAutopilot();
            double prior=Travel, initialSpeed=Speed;
            bool powered=gas || CruiseActive || AutopilotActive;
            Move(dt,gas,brake,handbrake,steerPressed,turnPressed);
            EmitRearContacts();
            RoadStation+=(Travel-prior)*(Reverse ? -1 : 1);
            FinishAutopilotTick(dt,Travel-prior);
            if(Service==null && runningTime>0) ConsumeFuel(runningTime,Travel-prior,initialSpeed,powered,brake || handbrake);
        }
        void ConsumeFuel(double seconds,double distance,double initialSpeed,bool powered,bool braking) {
            double speed=(initialSpeed+Speed)*0.5;
            double liters=0.75*seconds/3600;
            // Overrun fuel cut-off at road speeds when the engine is not delivering power.
            bool underLoad=powered && !braking && (accelerator>0.08 || CruiseActive || AutopilotActive);
            if(!underLoad && speed>6 && Speed<initialSpeed) liters=0;
            if(underLoad) {
                double roadLoad=Vehicle.CombinedConsumption*0.005+0.000043*speed*speed+Roughness*0.030+Math.Max(0,Grade)*0.72;
                liters+=distance*roadLoad/1000;
                liters+=Math.Max(0,Speed*Speed-initialSpeed*initialSpeed)*0.00009;
            }
            double consumed=Math.Min(FuelLiters,liters*Skills.Factor(SkillDriver,SkillKind.Fuel,3));
            fuelLiters-=consumed;
            FuelUsed+=consumed;
            if(OutOfFuel) StopEngine();
        }
        internal int DirectionLaneNumber {
            get {
                int lane=PhysicalLane;
                return Lane.Rules.FlowAt(lane)==LaneFlow.WithTraffic ? lane-Lane.Rules.FirstLane+1 :
                    Lane.Rules.FirstLane==0 && Lane.Rules.Total==1 ? 1 : 0;
            }
        }
        internal void KeepOwnSide(Road road) {
            var rules=road.Rules;
            int lane=rules.LaneAt(Lateral,road.HalfWidth);
            if(rules.FlowAt(lane)==LaneFlow.Oncoming || rules.FlowAt(selectedLane)==LaneFlow.Oncoming ||
                rules.FlowAt(requestedLane)==LaneFlow.Oncoming) {
                selectedLane=rules.DrivingLane(lane); requestedLane=0; lateralSpeed=0; alignmentPending=0;
                Lateral=rules.Center(selectedLane,road.HalfWidth);
            }
            int side=EstimatedSide(road);
            if(side!=0 && side*Lateral<0.34) Lateral=EstimatedHomeOffset(road);
        }
        void Move(double dt,bool gas,bool brake,bool handbrake,int steerPressed,int turnPressed) {
            gas=gas && EngineRunning;
            BeginContacts();
            BarrierContact=MarkedCrossing=false; LaneAdded=0;
            LaneCrossed=LaneLimit=BranchSelected=SteeringRejected=0;

            CurveWarning=0;
            int pressed=steerPressed;
            UpdateControls(dt,AutopilotActive || CruiseActive || !gas || brake || handbrake);
            ObserveSpecialLanes(dt);
            ExitNotice=null;
            ObserveRoadGeometry(dt);
            ObserveAccess(dt);
            ObserveTolls();
            ObserveFerry();
            ObserveBorder();
            RequestTurn(turnPressed);
            CruiseLowered=false;
            if(brake || handbrake || Reverse || Arrived) CancelCruise();
            BoundCruise();
            double topSpeed=Reverse ? 5.5 : Vehicle.MaxSpeed;
            double limit=Service==null?topSpeed:Math.Min(Service.Limit,SpeedLimit.Kph)/3.6;
            double grip=Grip();
            var outside=RoadShoulder(Math.Sign(Lateral));
            double offRoad=Math.Abs(ShoulderMix);
            if(shoulderTarget!=0 || offRoad>0.12) limit=Math.Min(limit,20/3.6);
            if(offRoad>0.12 && outside!=null) {
                grip*=1-offRoad*(outside.Soft ? 0.40 : 0.24);
                if(outside.Soft) limit=Math.Min(limit,9.5);
            }
            if(!Reverse && (AudioMix.Classify(Lane.Surface)==RoadSound.Gravel || AudioMix.Classify(Lane.Surface)==RoadSound.Dirt)) limit=Math.Min(limit,13);
            if((Lane.Context&RoadContext.Ford)!=0) limit=Math.Min(limit,4.5);
            if(Roughness>0) limit=Math.Min(limit,Vehicle.MaxSpeed*(1-0.77*Roughness));
            if(!Reverse && Speed>4) limit=PreviewRoad(limit,grip);
            double advisoryLimit=AdvisoryLimit();
            if(AutopilotActive || CruiseActive) limit=Math.Min(limit,advisoryLimit);
            if(upcomingPassage!=null && !upcomingPassage.SignOnly)
                limit=Math.Min(limit,Math.Sqrt((upcomingPassage.Single ? 36 : 105)+6.3*upcomingPassage.Distance));
            if(SingleLaneThroat(Lane)) limit=Math.Min(limit,7.2);
            else if(activePassage==Lane || IsNarrowWay(Lane)) limit=Math.Min(limit,11.5);
            if(!double.IsPositiveInfinity(gateDistance)) limit=Math.Min(limit,Math.Sqrt(6.4*Math.Max(0,gateDistance-1.65)));
            bool finalTarget=(Service==null || AutopilotActive) && !Reverse && !OffRoute && Route!=null && RouteIndex==Route.Roads.Length-1;
            if(finalTarget)
                limit=Math.Min(limit,Math.Sqrt(2+8*Math.Max(0,Route.DestinationOffset-Offset)));
            double autoTarget=AutopilotActive ? AutopilotGoal(limit,grip,dt,out pressed) : 0;
            if(AutopilotActive) {
                gas=autoTarget>Speed+0.08;
                brake=false; handbrake=false;
            }
            brakePressure=Approach(brakePressure,brake ? 1 : 0,dt*(brake ? 3.8 : 7));
            accelerator=Approach(accelerator,gas && !brake && !handbrake ? 1 : 0,dt*(gas ? 4 : 5.5));
            double rolling=0.14+0.00043*Speed*Speed+Roughness*0.48;
            double gradeRate=-9.81*Grade;
            double pull=Reverse ? 3.55*(1-Math.Min(1,Speed/topSpeed)) : Vehicle.Traction(Speed);
            double available=pull-rolling+gradeRate;
            double engineBrake=EngineRunning ? 0.28+0.016*Speed : 0;
            double rate=accelerator*pull-rolling-(1-accelerator)*engineBrake+gradeRate;
            if(CruiseActive) {
                double target=Math.Min(ControlSpeedLimit(grip),Math.Min(limit,PreviewCruise()));
                rate=Math.Max(-6*grip,Math.Min(2.6,(target-Speed)*2.8));
                if(target<Speed && Speed+rate*dt<target) rate=(target-Speed)/dt;
                if(target>Speed && Speed+rate*dt>target) rate=(target-Speed)/dt;
                rate=Math.Min(rate,available);
                if(target==0 && Speed<0.035) Speed=0;
            }
            if(AutopilotActive) {
                rate=Math.Max(-6*grip,Math.Min(2.65,(autoTarget-Speed)*3.4));
                if(dt>0 && (autoTarget-Speed)*(autoTarget-Speed-rate*dt)<0) rate=(autoTarget-Speed)/dt;
                if(autoTarget>0 || Speed>0.1) rate=Math.Min(rate,available);
                AutopilotAccelerating=rate>0.15;
                if(autoTarget==0 && Speed<0.035) Speed=0;
            }
            if(brake) rate=Math.Min(0,rate)-7.5*grip*brakePressure;
            else if(!gas) rate-=7.5*grip*brakePressure;
            if(handbrake) rate=Math.Min(0,rate)-10.5*grip;
            rate-=cornerSlip*(0.65+brakePressure*0.7);
            if(outside!=null && offRoad>0) rate-=offRoad*(outside.Soft ? 1.75 : 0.67);
            if(Speed>limit) rate=Math.Min(rate,-Math.Min(5,2+(Speed-limit)*2));
            CruiseAccelerating=CruiseActive && rate>0.18;
            if(!EngineRunning && Speed<=0.1) Speed=0;
            else {
                if(Service!=null) {
                    if(!AutopilotActive && !brake && !gas)rate=-.18-9.81*Grade;
                    rate=Math.Min(Service.Accel,Math.Max(-Service.Brake,rate));
                }
                double nextSpeed=Speed+rate*dt;
                if(Speed<=limit) nextSpeed=Math.Min(limit,nextSpeed);
                Speed=Math.Max(0,Math.Min(topSpeed,nextSpeed));
            }
            var immediate=Reverse || Lane.Length-Offset>12 ? null : Choices(Lane);
            double stopLine=Math.Max(0,Lane.Length-2.5);
            bool needsSide=!finalTarget && immediate!=null &&
                (immediate.Count>1 || (SharedTurn || Lane.Connections!=null) && immediate.Count>0) && Choose(Lane,immediate)==null;
            Steer(dt,pressed,brake,handbrake,
                needsSide && gas && !brake && !handbrake ||
                (AutopilotActive || Service!=null) && (ChangingLane || pressed!=0) && !Reverse);
            ConfirmLaneExit(dt);
            BoundCruise();
            WaitingForTurn=needsSide && Choose(Lane,immediate)==null && Offset+Speed*dt>=stopLine;
            if(WaitingForTurn) {
                double creep=Math.Max(0,stopLine-Offset);
                Offset+=creep; RecordMovement(creep); Speed=0; Blocked=false; CancelCruise(); return;
            }            if(Edge && Speed>8) Speed=Math.Max(8,Speed-3*dt);
            heading=Angle(heading+Angle(Lane.Angle+wheel*0.15-heading)*Math.Min(1,dt*(3+Speed/5)));
            double remaining=Speed*dt;
            bool stopForSpecial=false;
            if(!double.IsPositiveInfinity(gateDistance)) {
                double clearance=Math.Max(0,gateDistance-1.65);
                if(remaining>=clearance) {
                    remaining=clearance; stopForSpecial=true;
                }
            }
            Blocked=false;
            if(Arrived && gas && !Reverse) { Speed=0; return; }
            if(Arrived && Reverse && remaining>0) SetRoute(null);
            while(remaining>0) {
                bool finalEdge=(Service==null || AutopilotActive) && !Reverse && !OffRoute && Route!=null && RouteIndex==Route.Roads.Length-1;
                double finish=finalEdge ? Route.DestinationOffset : Lane.Length;
                double room=Reverse ? Offset : Math.Max(0,finish-Offset);
                if(!Reverse && finish>=Lane.Length-0.001 && room<=remaining+2) {
                    var nextRoad=Choose(Lane,Choices(Lane));
                    bool autoUnsafe=AutopilotActive && !finalEdge &&
                        (nextRoad==null || !AutopilotLaneAllows(Lane,nextRoad,PhysicalLane) ||
                         AutopilotHoldsLaneChange(nextRoad,requestedLane));
                    if(autoUnsafe || !finalEdge && (AccessBlocked(Lane,nextRoad) || TollBlocks(Lane,nextRoad) || nextRoad!=null && nextRoad.Ferry!=null ||
                        nextRoad!=null && WholeWayBlocked(Lane,nextRoad))) {
                        double clearance=Math.Max(0,room-1.65);
                        if(autoUnsafe && nextRoad==null && remaining>=clearance) autopilotFault="Дальнейший проезд по маршруту недоступен.";
                        if(remaining>=clearance) {
                            remaining=clearance; stopForSpecial=true;
                        }
                    }
                }
                var controlled=Reverse ? Lane.Back : Lane;
                double line=Math.Min(1.4,Lane.Length*0.45);
                if(RoadControls.Blocks(controlled)) {
                    double untilLine=Math.Max(0,(Reverse ? Offset : Lane.Length-Offset)-line);
                    if(remaining>=untilLine && room>=untilLine) {
                        Offset+=Reverse ? -untilLine : untilLine;
                        RecordMovement(untilLine); Speed=0;
                        RoadControls.ReachedLine(controlled);
                        break;
                    }
                }
                double moved=Math.Min(room,remaining);
                if(TollJourney!=null && Lane.Toll!=null) TollJourney.Meters+=moved;
                Offset+=Reverse ? -moved : moved;
                remaining-=moved;
                RecordMovement(moved);
                if(moved>0 && moved>=room-0.000001 && (!finalEdge || finish>=Lane.Length-0.001)) {
                    RoadControls.Passed(controlled);
                    double before=Speed;
                    Contact(Reverse ? Lane.Back.EndImpact : Lane.EndImpact);
                    if(before>0) remaining*=Speed/before;
                }
                if(finalEdge && Offset>=finish-0.001) {
                    Offset=finish; Arrived=true; Speed=0; CancelCruise(); break;
                }
                if(remaining<=0) break;
                var choices=Reverse ? null : Choices(Lane);
                var next=Reverse ? null : Choose(Lane,choices);
                if(next==null) {
                    WaitingForTurn=choices!=null && choices.Count>1;
                    Blocked=!WaitingForTurn; Speed=0; CancelCruise(); break;
                }
                if(choices.Count>1) Crossings++;
                if(Lane.Toll!=null && next.Toll==null && (TollExitPending || !FinishToll(next))) {
                    Speed=0; CancelCruise(); break;
                }
                Turns=Turns.Advance(Lane,next);
                double beforeBoundary=Speed;
                Contact(RoadTags.Boundary(Lane.Context,next.Context));
                if(beforeBoundary>0) remaining*=Speed/beforeBoundary;
                double angle=Angle(next.Angle-Lane.Angle),turn=Math.Abs(angle);
                double cornerSpeed=CornerSpeed(Lane,next,turn,grip);
                if(turn>=0.18 && Speed>cornerSpeed+0.7) {
                    slipDirection=Math.Sign(angle);
                    cornerSlip=Math.Max(cornerSlip,Math.Min(1.35,(Speed-cornerSpeed)/Math.Max(4,cornerSpeed*0.65)));
                }
                if(Route!=null && !OffRoute) {
                    if(RouteIndex>=0 && RouteIndex+1<Route.Roads.Length && next==Route.Roads[RouteIndex+1]) RouteIndex++;
                    else OffRoute=true;
                }
                PassedExit(Lane,next);
                PassToll(Lane,next);
                if(Lane==approvedFrom) approvedFrom=approvedTo=null;
                CarryPassage(next);
                CarryAlignment(next,angle);
                From=Lane.To; Lane=next; Offset=0;
                BoundCruise();
            }
            if(stopForSpecial) {
                Speed=0; CancelCruise();
                SpecialStop=stopForSpecial;
            }
        }
        public static bool CanTurnAround(Road lane,double offset,TurnState turns) {
            return lane.Back.Allowed && !SpecialRoad.WholeReversible(lane) &&
                !(lane.Features!=null && lane.Features.Divider==RoadDivider.Physical) &&
                (lane.Length-offset>=1.55 || turns.Advance(lane,lane.Back)!=null);
        }
        public bool TurnAround() {
            if(Speed>0.1 || !CanTurnAround(Lane,Offset,Turns)) return false;
            if(Lane.Toll!=null && Lane.Back.Toll==null && !FinishToll(Lane.Back)) return false;
            rearAxle.Clear(); CancelCruise();
            Turns=TurnState.Empty;
            From=Lane.To; Offset=Lane.Length-Offset; Lane=Lane.Back;
            Lateral=-Lateral; heading=Lane.Angle; Reverse=false; wheel=0;
            selectedLane=Lane.Rules.DrivingLane(PhysicalLane);
            if(selectedLane>0) Lateral=Lane.Rules.Center(selectedLane,Lane.HalfWidth);
            else if(EstimatedFlow) Lateral=EstimatedHomeOffset(Lane);
            requestedLane=branchSide=0; branchApproach=branchExit=null;

            confirmedApproach=confirmedExit=null; confirmationTime=0;
            lateralSpeed=cornerSlip=0;
            ResetSpecialLanes();
            ResetRoadGeometry();
            ResetAccess();
            if(Arrived) SetRoute(null);
            if(Route!=null) {
                if(RouteIndex<0 && Lane==Route.Roads[0]) RouteIndex=0;
                else OffRoute=true;
            }
            return true;
        }
    }
}

















