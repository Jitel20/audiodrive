using System;
using System.Globalization;

namespace AudioDrive {
    sealed class GameClock {
        static readonly int[] Speeds={1,2,3,5,10};
        internal DateTimeOffset Now { get; private set; }
        internal int Rate { get; private set; }
        internal bool Running { get; set; }
        internal GameClock(DateTimeOffset start) { Now=start; Rate=1; }
        internal static string Stamp(DateTimeOffset time) { return time.ToString("o",CultureInfo.InvariantCulture); }
        internal static bool TryRead(string value,out DateTimeOffset time) {
            return DateTimeOffset.TryParseExact(value,"o",CultureInfo.InvariantCulture,DateTimeStyles.None,out time);
        }
        internal static DateTimeOffset NextAlarm(DateTimeOffset now,int hour,int minute) {
            var target=new DateTimeOffset(now.Year,now.Month,now.Day,hour,minute,0,now.Offset);
            return target<=now ? target.AddDays(1) : target;
        }
        internal void SetRate(int index) { Rate=Speeds[Math.Max(0,Math.Min(Speeds.Length-1,index))]; }
        internal int RateIndex { get { return Array.IndexOf(Speeds,Rate); } }
        internal void JumpTo(DateTimeOffset time) {
            if(time<Now) throw new ArgumentOutOfRangeException("time");
            Now=time;
        }
        internal void Advance(double realSeconds,Action<double> simulate) {
            if(!Running) return;
            double remaining=Math.Min(0.10,realSeconds);
            while(Running && remaining>0.000000001) {
                int rate=Rate;
                double step=Math.Min(0.03,remaining*rate);
                simulate(step);
                Now=Now.AddTicks((long)Math.Round(step*TimeSpan.TicksPerSecond));
                remaining-=step/rate;
            }
        }
        internal string Describe(bool twelveHour,bool seconds,bool numericDate) {
            var russian=CultureInfo.GetCultureInfo("ru-RU");
            string format=(twelveHour ? "h:mm" : "HH:mm")+(seconds ? ":ss" : "");
            string period=twelveHour ? (Now.Hour<12 ? " до полудня" : " после полудня") : "";
            return Now.ToString(format,russian)+period+". "+Now.ToString(numericDate ? "dd.MM.yyyy" : "d MMMM yyyy 'года'",russian)+".";
        }
    }
}
