using System;
using System.Windows.Forms;

namespace AudioDrive {
    sealed partial class GameWindow {
        bool tripActive;

        void OpenTripScreen(DriverProfiles profiles,bool openBase) {
            tripActive=false;
            lastMessage="";
            var screen=new TripScreen(driving,this,profiles!=null);
            trip=screen;
            screen.KeyDown+=TripKeyDown;
            screen.KeyUp+=TripKeyUp;
            screen.Deactivate+=(s,e)=>{
                if(trip!=screen) return;
                tripActive=false;
                Pause();
            };
            screen.Activated+=(s,e)=>{
                if(trip!=screen) return;
                tripActive=true;
                Resume();
            };
            screen.MenuChange+=open=>{ if(open) { speech.QuietNvda(); Pause(); } else Resume(); };
            screen.MenuChoice+=TripMenuChoice;
            screen.Shown+=(s,e)=>{
                if(!openBase && (profiles==null||profiles.Active.TransitJob==null)) {
                    session.Ready();
                    Resume();
                    return;
                }
                Pause();
                screen.BeginInvoke(new Action(()=>{
                    if(trip!=screen || session.Closing) return;
                    try {
                        transitBusy=true;
                        if(profiles.Active.TransitJob!=null) {
                            screen.SetMenu(true);
                            try { ResumeTransit(); }
                            finally { if(trip==screen) screen.SetMenu(false); }
                        } else UseBase(initialEntry:true);
                        if(trip!=screen) return;
                        profiles.Active.Started=true;
                        SaveTripTime();
                    }
                    catch(Exception error) { ShowResult("Не удалось выполнить действие на базе. "+error.Message); }
                    finally {
                        transitBusy=false;
                        if(trip==screen) { session.Ready(); Resume(); }
                    }
                }));
            };
            screen.FormClosing+=(s,e)=>{
                if(busy || session.Closing) { e.Cancel=true; return; }
                Pause(false);
                session.BeginClose();
                if(!updateStarted && tripProfiles!=null) {
                    for(;;) {
                        try { SaveTripTime(); break; }
                        catch(Exception error) {
                            Diagnostics.Record(root,"profile.exit",error);
                            int choice=ChoiceScreen.Choose(screen,"Не удалось сохранить поездку. "+error.Message,
                                "Повторить сохранение","Остаться в поездке","Выйти без сохранения");
                            if(choice==0) continue;
                            if(choice==2) break;
                            e.Cancel=true; session.CancelClose(); Resume(); return;
                        }
                    }
                }
                screen.ReleaseSurface();
            };
            screen.FormClosed+=(s,e)=>{
                session.End();
                session=null;
                tripActive=false;
                trip=null;
                StopSapi();
                lastMessage="";
                tripProfiles=null;
                sound.EndTripAudio(); sound.MenuMusic=true; Show(); home.Focus();
            };
            sound.MenuMusic=false;
            Hide(); screen.Show();
        }

        void Resume() {
            if(trip==null || car==null || !session.TryResume(tripActive,trip.MenuOpen,transitBusy || busy,out var firstStart)) return;
            driving.Focus();
            RadioPosition();
            clock.Restart(); timer.Start();
            sound.Ferry=car.RidingFerry!=null;
            sound.Speed = (float)car.Speed;
            sound.WindowsOpen=car.WindowsOpen;
            sound.EngineRunning=car.EngineRunning;
            sound.Surface = AudioMix.Classify(car.Lane.Surface);
            acousticRoad=car.Lane; acousticTravel=car.Travel;
            sound.Context=roadAcoustics.Sample(world,car.Lane,car.X,car.Y);
            sound.Grade=(float)car.Grade; sound.Roughness=(float)car.Roughness; sound.Train=(float)car.RoadControls.Train;
            if(environmentEnabled) sound.Environment=environment.Sample(world,car.X,car.Y,car.Heading,car.Lane,0,false,car.PhysicalLane,car.ShoulderMix);
            sound.Running = true;
            if(firstStart) {
                if(trainingJourney!=null) trainingJourney.RequestPrompt();
                else Say(car.RidingFerry!=null ? "Вы на пароме. F11 сообщает время до прибытия." : JourneyAnnouncements.RoadPosition(car),true,SpeechGroup.Road);
            }
        }
        void Pause(bool checkpoint=true) {
            trainingJourney?.ResetFocus();
            held.Clear(); controls.Clear(); sound.Throttle = false;
            if(session==null || !session.Pause()) return;
            ClearHints();
            timer.Stop(); sound.Running = false; sound.SetRoadWarning(null); StopSapi();
            if(checkpoint) CheckpointTime();
        }
        async void AutoCheckpoint() {
            simulation.ResetCheckpoint();
            var owner=session;
            var profiles=tripProfiles;
            try {
                profiles.Active.GameTime=GameClock.Stamp(tripTime.Now);
                profiles.Active.VehiclePosition=ParkedVehicle.Capture(world,car);
                await profiles.AutoSave(root,tripOnly:true);
            } catch(Exception error) {
                Diagnostics.Record(root,"profile.autosave",error);
                if(!IsDisposed && owner==session && !owner.Closing) Say("Не удалось сохранить поездку. "+error.Message,false,SpeechGroup.Status);
            }
        }
        void SaveTripTime() => SaveTripTime(false);
        void SaveTripTime(bool checkpoint) {
            if(tripProfiles==null || tripTime==null) return;
            tripProfiles.Active.GameTime=GameClock.Stamp(tripTime.Now);
            tripProfiles.Active.VehiclePosition=ParkedVehicle.Capture(world,car);
            if(checkpoint) tripProfiles.Checkpoint(root);
            else tripProfiles.Save(root);
            simulation.ResetCheckpoint();
        }
        void CheckpointTime() {
            try { SaveTripTime(checkpoint:true); }
            catch(Exception error) { Diagnostics.Record(root,"profile.checkpoint",error); simulation.ResetCheckpoint(); Say("Не удалось сохранить поездку. "+error.Message,false,SpeechGroup.Status); }
        }
    }
}
