using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    sealed class JourneyAnnouncements {
        static readonly string[] Directions={"на север","на северо-восток","на восток","на юго-восток",
            "на юг","на юго-запад","на запад","на северо-запад"};
        internal static readonly string[] PolishDirections={"północ","północny wschód","wschód","południowy wschód","południe","południowy zachód","zachód","północny zachód"};
        static readonly string[] EnglishDirections={"north","northeast","east","southeast","south","southwest","west","northwest"};
        readonly World world;
        readonly List<string> pending=new List<string>();
        readonly List<string> boundaries=new List<string>();
        Road road;
        AdministrativeArea[] current, candidate;
        double untilSample, sinceCandidate;
        double lastX,lastY;

        public JourneyAnnouncements(World world,Drive car) {
            this.world=world;
            road=car.Lane;
            Center(car,out lastX,out lastY);
            current=At(lastX,lastY);
        }
        static void Center(Drive car,out double x,out double y) {
            double progress=car.Offset/car.Lane.Length;
            x=car.From.X+(car.Lane.To.X-car.From.X)*progress;
            y=car.From.Y+(car.Lane.To.Y-car.From.Y)*progress;
        }
        static bool SameArea(AdministrativeArea a,AdministrativeArea b) {
            return a.Level==b.Level && string.Equals(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase);
        }
        AdministrativeArea[] At(double x,double y) {
            return world.AreasAt(x,y).OrderBy(a=>a.Level).ThenBy(a=>a.Name)
                .GroupBy(a=>Tuple.Create(a.Level,a.Name)).Select(g=>g.First()).ToArray();
        }
        public static string RoadPosition(Drive car) {
            double direction=car.Lane.Angle+(car.Reverse ? Math.PI : 0);
            int bearing=((int)Math.Round(direction/(Math.PI/4))+8)%8;
            string name=car.Lane.Name;
            bool unnamed=string.IsNullOrWhiteSpace(name) || name=="Безымянная дорога";
            if(GameLanguage.Code==GameLanguage.Polish) {
                string road=unnamed ? "Droga bez nazwy." : $"Jesteś na drodze: {name}.";
                return $"{road} Kierunek jazdy: {PolishDirections[bearing]}.";
            }
            if(GameLanguage.Code==GameLanguage.English) {
                string position=unnamed ? "Unnamed road." : $"You are on {name}.";
                return $"{position} Heading {EnglishDirections[bearing]}.";
            }
            string location=unnamed ?
                "Дорога без названия." : "Вы находитесь на "+name+".";
            return location+" Движетесь "+Directions[bearing]+".";
        }
        public bool Observe(Drive car,double elapsed) {
            if(road!=car.Lane) {
                bool namedChange=!string.Equals(road.Name,car.Lane.Name,StringComparison.CurrentCultureIgnoreCase);
                bool unnamedTurn=car.Lane.Name=="Безымянная дорога" && road.WayId!=car.Lane.WayId &&
                    Math.Abs(Drive.Angle(road.Angle-car.Lane.Angle))>0.65;
                if(namedChange || unnamedTurn) pending.Add(RoadPosition(car));
                road=car.Lane;
            }
            if(world.Administration.Count==0) return false;
            untilSample-=elapsed;
            sinceCandidate+=elapsed;
            if(untilSample>0) return false;
            untilSample=0.22;
            double x,y;
            Center(car,out x,out y);
            if(candidate==null && Math.Abs(x-lastX)+Math.Abs(y-lastY)<0.05) return false;
            lastX=x; lastY=y;
            var next=At(x,y);
            if(SignatureMatches(next,current)) { candidate=null; return false; }
            if(candidate==null || !SignatureMatches(next,candidate)) { candidate=next; sinceCandidate=0; return false; }
            if(sinceCandidate<0.45) return false;
            var entered=next.Where(area=>!current.Any(old=>SameArea(area,old))).Select(area=>"«"+area.Name+"»");
            var left=current.Where(area=>!next.Any(now=>SameArea(area,now)) &&
                !next.Any(now=>now.Level==area.Level)).Select(area=>"«"+area.Name+"»");
            string destinations=string.Join(", ",entered.Distinct()), origins=string.Join(", ",left.Distinct());
            if(origins!="") boundaries.Add(GameLanguage.Text("Вы покинули территорию ","You have left ")+origins+".");
            if(destinations!="") boundaries.Add(GameLanguage.Text("Вы пересекли границу. Текущая территория: ","Border crossed. Current area: ")+destinations+".");
            current=next; candidate=null;
            return origins!="" || destinations!="";
        }
        static bool SignatureMatches(AdministrativeArea[] a,AdministrativeArea[] b) {
            return a.Length==b.Length && !a.Where((area,i)=>!SameArea(area,b[i])).Any();
        }
        public string TakeBoundary() {
            if(boundaries.Count==0) return null;
            string report=string.Join(" ",boundaries.Distinct());
            boundaries.Clear();
            return report;
        }
        public string Take() {
            if(pending.Count==0) return null;
            string report=string.Join(" ",pending.Distinct());
            pending.Clear();
            return report;
        }
    }
}
