using System.Windows.Forms;

namespace AudioDrive;

internal static class TripKeys {
    internal static DrivingControl ControlFor(Keys key) => key switch {
        Keys.W=>DrivingControl.Gas, Keys.S=>DrivingControl.Brake, Keys.Space=>DrivingControl.Handbrake,
        Keys.A=>DrivingControl.LaneLeft, Keys.D=>DrivingControl.LaneRight,
        Keys.Left=>DrivingControl.TurnLeft, Keys.Right=>DrivingControl.TurnRight,
        _=>DrivingControl.None
    };
    internal static bool IsRadio(Keys key) => key is (Keys.Control|Keys.R) or (Keys.Control|Keys.Shift|Keys.R)
        or (Keys.Control|Keys.PageUp) or (Keys.Control|Keys.PageDown);
    internal static bool IsHelp(Keys key) => key is Keys.F1 or (Keys.Control|Keys.F1);
    internal static bool IsShortcut(Keys key) => IsRadio(key) || IsHelp(key) || key is
        (Keys.Control|Keys.M) or (Keys.Control|Keys.T) or (Keys.Control|Keys.N) or (Keys.Control|Keys.U)
        or (Keys.Control|Keys.H) or (Keys.Control|Keys.Shift|Keys.T) or (Keys.Shift|Keys.F3) or (Keys.Shift|Keys.L)
        or (Keys.Shift|Keys.U) or (Keys.Shift|Keys.W);
    internal static bool IsCommand(Keys key) => IsShortcut(key) || key is
        Keys.K or Keys.T or Keys.Oemplus or Keys.OemMinus or Keys.Add or Keys.Subtract or Keys.D0
        or >=Keys.F2 and <=Keys.F11 or Keys.B or Keys.F or Keys.L or Keys.Q or Keys.I or Keys.J
        or Keys.U or Keys.PageUp or Keys.PageDown or Keys.P or Keys.E or Keys.R or Keys.H or Keys.C;
    internal static bool BlockedOnFerry(Keys key) => ControlFor(key)!=DrivingControl.None ||
        key is (Keys.Shift|Keys.U) or (Keys.Shift|Keys.W) or Keys.E or Keys.J or Keys.R or Keys.K
            or Keys.P or Keys.PageUp or Keys.PageDown;
}
