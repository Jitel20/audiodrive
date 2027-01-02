using System;
using System.Windows.Forms;

namespace AudioDrive {
    sealed partial class GameWindow {
        void TripKeyUp(object sender,KeyEventArgs e) {
            if(sender!=trip) return;
            held.Remove(e.KeyCode);
            controls.Release(TripKeys.ControlFor(e.KeyCode));
        }

        void ManualControl() {
            if(!car.AutopilotActive) return;
            car.StopAutopilot();
            Say("Ручное управление.",true,SpeechGroup.Vehicle);
        }

        void TripKeyDown(object sender,KeyEventArgs e) {
            if(sender!=trip || trip==null || busy || session.Closing) return;
            if(e.Modifiers!=Keys.None && !TripKeys.IsShortcut(e.KeyData)) return;
            if(trip.ModifiersHeld(e.Shift,e.Control)) return;
            if(car?.RidingFerry!=null && TripKeys.BlockedOnFerry(e.KeyData)) { e.Handled=true; return; }
            bool fullHelp=e.KeyData==(Keys.Control|Keys.F1);
            bool phone=e.KeyData==(Keys.Control|Keys.T), landmarks=e.KeyData==(Keys.Control|Keys.M),
                navigator=e.KeyData==(Keys.Control|Keys.N), accessories=e.KeyData==(Keys.Control|Keys.U);
            bool roadTags=e.KeyData==(Keys.Control|Keys.Shift|Keys.T);
            bool radio=TripKeys.IsRadio(e.KeyData);
            bool fullLocation=e.KeyData==(Keys.Shift|Keys.L);
            bool turnaround=e.KeyData==(Keys.Shift|Keys.U);
            if(e.KeyCode==Keys.F1) {
                e.Handled=true;
                if(fullHelp) ShowHelp();
                else SpeakStatus(LocalizedHotkeys,SpeechGroup.Requested);
                return;
            }
            if(car==null || trip.MenuOpen || paused || !driving.Focused) return;
            if(e.KeyData==(Keys.Shift|Keys.W)) {
                e.Handled=true;
                controls.BlockGasUntilRelease();
                car.WindowsOpen=ToggleCabinWindows(car.WindowsOpen);
                return;
            }
            if(e.Control) {
                e.Handled=true;
                if(radio) { RadioPosition(); if(e.KeyData==(Keys.Control|Keys.R)) { trip.SetMenu(true); try { RadioMenu(); } finally { if(trip!=null) trip.SetMenu(false); } } else Say(e.KeyData==(Keys.Control|Keys.Shift|Keys.R) ? sound.Radio.Toggle() : sound.Radio.Step(e.KeyCode==Keys.PageUp ? 1 : -1),true,SpeechGroup.Requested); }
                else if(e.KeyData==(Keys.Control|Keys.H)) Say(RoadLevels.Describe(world,car),true,SpeechGroup.Requested);
                else if(roadTags) ShowCurrentRoadTags();
                else if(phone) OpenTripApp(ShowPhone);
                else if(landmarks) OpenLandmarksShortcut();
                else if(accessories) OpenInventoryShortcut(true);
                else if(e.KeyCode==Keys.N) OpenTripApp(Navigator);
                return;
            }
            if(e.KeyCode==Keys.P) {
                e.Handled=true;
                if(held.Add(Keys.P)) ToggleAutopilot();
                return;
            }
            var movement=TripKeys.ControlFor(e.KeyData);
            if(movement!=DrivingControl.None) {
                e.Handled=true;
                if(!controls.Press(movement)) return;
                ManualControl();
                if(movement is DrivingControl.Handbrake or DrivingControl.Brake) {
                    if(movement==DrivingControl.Handbrake) sound.Play(Cue.Handbrake);
                    if(car.CruiseActive) { car.CancelCruise(); Say("Круиз выключен тормозом.",true); }
                }
                return;
            }
            if(e.KeyCode==Keys.R || turnaround || e.KeyCode==Keys.K) ManualControl();
            switch (e.KeyCode) {
                case Keys.B:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) {
                        if(!car.SeatBeltFastened && car.Accessories.Contains(ItemKind.BeltPlug)) {
                            Say("Снимите заглушку ремня безопасности через меню аксессуаров.",true,SpeechGroup.Requested); return;
                        }
                        car.ToggleSeatBelt();
                        if(WarningAudioAvailable) sound.Play(car.SeatBeltFastened ? Cue.BeltFastened : Cue.BeltReleased);
                        else Say(SeatBeltStatus(),true,SpeechGroup.Requested);
                    }
                    return;
                case Keys.I:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) OpenInventoryShortcut(false);
                    return;
                case Keys.C:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) Say(TaxiDriver==null ? "Кошелёк доступен в поездке за персонажа." : string.Join(" ",money.DescribeWallet(TaxiDriver)),true,SpeechGroup.Requested);
                    return;
                case Keys.Q:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) Say(NeedsStatus(),true,SpeechGroup.Requested);
                    return;
                case Keys.T:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) Say(FormatTime(tripTime.Now),true,SpeechGroup.Requested);
                    return;
                case Keys.Oemplus: case Keys.Add: case Keys.OemMinus: case Keys.Subtract: case Keys.D0:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) {
                        int change=e.KeyCode==Keys.Oemplus || e.KeyCode==Keys.Add ? 1 : -1;
                        SetTimeRate(e.KeyCode==Keys.D0 ? 0 : tripTime.RateIndex+change);
                    }
                    return;
                case Keys.F:
                    e.Handled=true;
                    if(held.Add(Keys.F)) Say(FuelStatus()+car.FuelRange(),true,SpeechGroup.Requested);
                    return;
                case Keys.F11:
                    e.Handled=true;
                    if(held.Add(Keys.F11)) InteractWithPoint();
                    return;
                case Keys.F2: e.Handled=true; if (held.Add(e.KeyCode)) Say(SpeedStatus(),true,SpeechGroup.Requested); return;
                case Keys.F3: e.Handled=true; if (held.Add(e.KeyCode)) Say(e.Shift ? car.NamedJunction(NamedRoad) : Junction(car.NextJunction()),true,SpeechGroup.Requested); return;
                case Keys.F4: e.Handled=true; if (held.Add(e.KeyCode)) Say(RoadStatus(),true,SpeechGroup.Requested); return;
                case Keys.F5: e.Handled=true; if (held.Add(e.KeyCode)) Say(Surroundings(),true,SpeechGroup.Requested); return;
                case Keys.F6: e.Handled=true; if (held.Add(e.KeyCode)) Say(VehicleSummary(),true,SpeechGroup.Requested); return;
                case Keys.F7: e.Handled=true; if (held.Add(e.KeyCode) && lastMessage != "") Say(lastMessage,true,SpeechGroup.Requested); return;
                case Keys.F8: e.Handled=true; if(held.Add(e.KeyCode)) ReportRoute(); return;
                case Keys.F9: e.Handled=true; if(held.Add(e.KeyCode))
                    Say(car.UpcomingLaneStatus()+car.AccessStatus()+car.RoadGeometryStatus()+car.RoadControls.Describe(),true,SpeechGroup.Requested); return;
                case Keys.K:
                    e.Handled=true; if(held.Add(e.KeyCode)) ToggleCruise(); return;
                case Keys.PageUp: case Keys.PageDown:
                    e.Handled=true; if(held.Add(e.KeyCode)) ChangeCruise(e.KeyCode==Keys.PageUp ? 5 : -5); return;
                case Keys.L:
                    e.Handled=true;
                    if(held.Add(Keys.L)) {
                        if(fullLocation) { trip.SetMenu(true); ShowMapLocation(); }
                        else Say(string.Join(". ",MapLocation.Describe(world,car,false))+".",true,SpeechGroup.Requested);
                    }
                    return;
                case Keys.F10: e.Handled=true; if(held.Add(e.KeyCode)) RebuildShortcut(); return;
                case Keys.E:
                    if(held.Add(Keys.E)) ToggleIgnition();
                    break;
                case Keys.J:
                    if(held.Add(Keys.J)) {
                        if(!car.EngineRunning) { sound.Play(Cue.SteeringRejected); break; }
                        sound.Wipers=!sound.Wipers;
                        Say(sound.Wipers ? "Стеклоочистители включены." : "Стеклоочистители выключены.",true,SpeechGroup.Requested);
                    }
                    break;
                case Keys.R:
                    if (held.Add(e.KeyCode)) {
                        if (car.Speed > 0.1) Say("Остановитесь для смены передачи.",true);
                        else { car.Reverse = !car.Reverse; atEnd = false; sound.Play(Cue.Gear); Say(car.Reverse ? "Задний ход." : "Передний ход.",true); }
                    }
                    break;
                case Keys.U:
                    if(!turnaround) {
                        if(held.Add(e.KeyCode)) Say(AccessoriesStatus(),true,SpeechGroup.Requested);
                        e.Handled=true; return;
                    }
                    if (held.Add(e.KeyCode)) {
                        bool follow=trainingJourney?.IsAssignment(car.Route)==true && car.RouteIndex<0;
                        bool turned = car.TurnAround();
                        if (turned) { atEnd=false; lastNotice=null; }
                        if(turned && follow)
                            Say(GameLanguage.Text("Разворот выполнен. ","U-turn complete. ")+car.Guidance(),true,SpeechGroup.Requested);
                        else Say(turned ? "Разворот. " + RoadStatus() : "Для разворота нужна остановка на двусторонней дороге.",true);
                    }
                    break;
                case Keys.H: if (held.Add(e.KeyCode)) sound.Play(Cue.Horn); break;
                default: return;
            }
            e.Handled=true;
        }
        async void RebuildShortcut() {
            if(car.Route!=null) trip.SetMenu(true);
            await RebuildRoute();
        }
    }
}
