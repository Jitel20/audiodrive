using System.Collections.Generic;

namespace AudioDrive;

internal enum DrivingControl { None, Gas, Brake, Handbrake, LaneLeft, LaneRight, TurnLeft, TurnRight }

internal readonly record struct DrivingFrame(bool Gas,bool Brake,bool Handbrake,int Lane,int Turn) {
    internal bool Braking => Brake || Handbrake;
}

// Raw input and ordinary key events can both report the same press. Pedals
// follow the held state, while each distinct maneuver consumes one step.
internal sealed class DrivingInput {
    const int Limit=8;
    readonly Queue<DrivingControl> commands=new(Limit);
    int down;
    bool gasBlocked;
    static int Bit(DrivingControl control) => 1<<(int)control;
    bool Held(DrivingControl control) => (down&Bit(control))!=0;

    internal bool Press(DrivingControl control) {
        if(control==DrivingControl.None || Held(control) || (control==DrivingControl.Gas && gasBlocked)) return false;
        down|=Bit(control);
        if(control is DrivingControl.LaneLeft or DrivingControl.LaneRight or DrivingControl.TurnLeft or DrivingControl.TurnRight) {
            if(commands.Count==Limit) return false;
            commands.Enqueue(control);
        }
        return true;
    }
    internal void Release(DrivingControl control) {
        down&=~Bit(control);
        if(control==DrivingControl.Gas) gasBlocked=false;
    }
    internal void BlockGasUntilRelease() {
        down&=~Bit(DrivingControl.Gas);
        gasBlocked=true;
    }
    internal DrivingFrame Next() {
        commands.TryDequeue(out var command);
        int lane=command switch { DrivingControl.LaneLeft=>-1, DrivingControl.LaneRight=>1, _=>0 };
        int turn=command switch { DrivingControl.TurnLeft=>-1, DrivingControl.TurnRight=>1, _=>0 };
        return new(Held(DrivingControl.Gas),Held(DrivingControl.Brake),Held(DrivingControl.Handbrake),lane,turn);
    }
    internal void Clear() {
        down=0;
        gasBlocked=false;
        commands.Clear();
    }
}
