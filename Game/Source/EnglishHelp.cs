namespace AudioDrive {
    sealed partial class GameWindow {
        const string EnglishHotkeys=
            "In menus, use Up and Down to move, Enter to select and Escape to go back. "+
            "While driving, F1 announces the keyboard shortcuts and Ctrl+F1 opens Help. Tab opens the drive menu. E starts or stops the engine after you stop. "+
            "J toggles wipers, Shift+W opens or closes the windows, W accelerates, S brakes, A and D change lanes or pull onto the shoulder. "+
            "Left and Right select a turn. Space applies the parking brake, R changes gear after you stop, Shift+U turns around, B toggles the seat belt and H sounds the horn. "+
            "K toggles cruise control, Page Up and Page Down adjust it by 5 kilometers per hour and P toggles autopilot when a route is set. "+
            "F2 reads speed and speed limit, F3 checks the next fork, Shift+F3 checks the next named intersection, F4 reports the road and lanes, F5 lists nearby places and F6 reports vehicle status. "+
            "F7 repeats the last message, F8 gives route guidance, F9 checks upcoming road alerts, F10 recalculates the route and F11 interacts with a nearby place. "+
            "F checks fuel, Q checks hunger, thirst and energy, C checks your money, L reports your location and Shift+L opens location details. "+
            "T reads game time and date. Equals and Minus adjust game speed and 0 restores normal speed. "+
            "Ctrl+M opens points of interest, Ctrl+N opens navigation and Ctrl+T opens the phone. "+
            "Ctrl+R opens the radio, Ctrl+Page Up and Ctrl+Page Down switch stations, Ctrl+Shift+R toggles the radio and Ctrl+H checks roads and tracks above and below. "+
            "Ctrl+Shift+T opens road tags, I opens inventory, U checks accessories and Ctrl+U opens the accessories menu.";

        const string EnglishTransitHelp=
            "E toggles power. W accelerates and S brakes. A and D change lanes on roads. "+
            "F4 reports the current road or track segment, F5 lists nearby places, Ctrl+M searches for places, L reports your location, Shift+L opens location details and Ctrl+Shift+T shows road or track tags. "+
            "In a bus, minibus or trolleybus, Left and Right select a turn. F3 checks the next fork. In a tram, Shift+F3 checks the next street crossing. "+
            "F8 gives route guidance, Ctrl+N recalculates the route to the stop and Shift+U turns around in place. "+
            "To board passengers, use the outermost available lane on the same side as the stop. Alt+F4 saves the service and exits to the main menu. "+
            "X operates the doors, V makes an announcement, P toggles autopilot, F2 reads speed, F7 checks the stop, F9 checks the service and F10 reports passengers. "+
            "Ctrl+R opens the radio, Ctrl+Shift+R toggles it and Ctrl+H checks roads and tracks above and below. "+
            "Ctrl+T opens the phone, T reads the time and Plus and Minus adjust game speed. Shift+W toggles windows on surface vehicles. Tab opens the menu.";

        static string LocalizedHotkeys=>GameLanguage.Text(HotkeySummary,EnglishHotkeys,PolishHotkeys);
        static string LocalizedTransitHelp=>GameLanguage.Text(TransitHelp,EnglishTransitHelp,PolishTransitHelp);
    }
}
