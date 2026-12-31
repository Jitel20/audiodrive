namespace AudioDrive {
    sealed partial class GameWindow {
        const string PolishHotkeys=
            "W menu strzałki w górę i w dół zmieniają pozycję, Enter wybiera, Escape wraca. "+
            "Podczas jazdy F1 podaje skróty klawiszowe, a Ctrl+F1 otwiera pełną pomoc. Tab otwiera menu jazdy. E uruchamia silnik i wyłącza go po zatrzymaniu. "+
            "J włącza i wyłącza wycieraczki, Shift+W otwiera i zamyka okna, W to gaz, S to hamulec, A i D zmieniają pas lub zjeżdżają na pobocze. "+
            "Strzałki w lewo i w prawo wybierają skręt. Spacja to hamulec ręczny, R zmienia bieg po zatrzymaniu, Shift+U zawraca, B zapina i odpina pas bezpieczeństwa, H to klakson. "+
            "K włącza i wyłącza tempomat, Page Up i Page Down zmieniają jego prędkość o 5 kilometrów na godzinę, a P włącza i wyłącza autopilota, gdy trasa jest wyznaczona. "+
            "F2 podaje prędkość i ograniczenie, F3 najbliższe rozwidlenie, Shift+F3 najbliższe skrzyżowanie z drogą o znanej nazwie, F4 drogę i pasy, F5 miejsca w pobliżu, F6 stan samochodu. "+
            "F7 powtarza ostatni komunikat, F8 podaje wskazówkę trasy, F9 ostrzeżenia drogowe, F10 wyznacza trasę ponownie, a F11 pozwala skorzystać z pobliskiego miejsca. "+
            "F podaje paliwo, Q głód, pragnienie i energię, C pieniądze, L położenie, a Shift+L otwiera szczegóły położenia. "+
            "T podaje czas i datę gry. Znak równości i minus zmieniają tempo czasu, a 0 przywraca normalne. "+
            "Ctrl+M otwiera punkty orientacyjne, Ctrl+N nawigację, Ctrl+T telefon. "+
            "Ctrl+R otwiera radio, Ctrl+Page Up i Ctrl+Page Down zmieniają stacje, Ctrl+Shift+R włącza i wyłącza radio, a Ctrl+H podaje drogi i tory powyżej i poniżej. "+
            "Ctrl+Shift+T otwiera tagi drogi, I ekwipunek, U podaje stan akcesoriów, a Ctrl+U otwiera menu akcesoriów.";

        const string PolishTransitHelp=
            "E włącza i wyłącza zasilanie. W przyspiesza, S hamuje. A i D zmieniają pas na drodze. "+
            "F4 podaje bieżący odcinek drogi lub toru, F5 miejsca w pobliżu, Ctrl+M wyszukuje miejsca, L podaje położenie, Shift+L otwiera szczegóły położenia, a Ctrl+Shift+T tagi drogi lub toru. "+
            "W autobusie, minibusie i trolejbusie strzałki w lewo i w prawo wybierają skręt, a F3 podaje najbliższe rozwidlenie. W tramwaju Shift+F3 podaje najbliższe skrzyżowanie z ulicą. "+
            "F8 podaje wskazówkę trasy, Ctrl+N wyznacza na nowo drogę do przystanku, a Shift+U zawraca w miejscu. "+
            "Aby wpuścić pasażerów, zatrzymaj się na skrajnym dostępnym pasie po stronie przystanku. Alt+F4 zapisuje kurs i wraca do menu głównego. "+
            "X otwiera i zamyka drzwi, V wygłasza zapowiedź, P włącza i wyłącza autopilota, F2 podaje prędkość, F7 przystanek, F9 przebieg kursu, a F10 pasażerów. "+
            "Ctrl+R otwiera radio, Ctrl+Shift+R włącza je i wyłącza, a Ctrl+H podaje drogi i tory powyżej i poniżej. "+
            "Ctrl+T otwiera telefon, T podaje czas, a plus i minus zmieniają tempo czasu gry. Shift+W otwiera i zamyka okna w pojazdach naziemnych. Tab otwiera menu.";

        static readonly string[] PolishHelp={
            "Pierwsze kroki",
            "Pobierz region w menu „Zarządzanie mapami”. W menu „Postacie” utwórz kierowcę i wybierz adres stałej bazy w kraju pierwszego obywatelstwa. Nowa postać zaczyna grę w bazie. W swobodnej jeździe wybierz dowolny dostępny adres lub miejsce. Mapa szkoleniowa jest w menu „Pomoc i szkolenie”.",
            "", "Jazda i skróty klawiszowe", PolishHotkeys,
            "Naciśnij raz A lub D, aby zmienić pas. Dźwięk potwierdza manewr, a gra podaje nowy pas, licząc od lewej. Strzałkami w lewo i w prawo wybierz skręt z odpowiedniego pasa. Ze skrajnego pasa A lub D pozwala zjechać na dostępne pobocze przy prędkości do 20 km/h. Krótki dźwięk po danej stronie ostrzega przed krawędzią drogi lub ruchem z przeciwka. Zmiana pasa działa tylko w twoim kierunku jazdy. Na biegu wstecznym można zająć dostępny pas w swoim kierunku, jeśli jest on na mapie. Opadający ton po stronie zakrętu ostrzega, że dojeżdżasz do niego za szybko.",
            "Hamulec wyłącza tempomat. Naciśnięcie klawisza jazdy przejmuje sterowanie od autopilota. Menu jazdy i inne okna wstrzymują jazdę.",
            "", "Nawigacja i miejsca w pobliżu",
            "W nawigacji wybierz adres lub miejsce. Punkty orientacyjne pozwalają przeszukiwać mapę, sprawdzać tagi i wyznaczać trasę. Aby skorzystać z miejsca, zatrzymaj się nie dalej niż 50 metrów od niego, odepnij pas klawiszem B i naciśnij F11.",
            "", "Komunikacja miejska",
            "W stałej lub wynajętej bazie otwórz „Zlecenia specjalne”, a potem „Komunikacja miejska”. Jeden z końców trasy musi leżeć w promieniu 50 km. Potrzebne jest pozwolenie na pracę w kraju odjazdu. Ukończone kursy można ponownie pokazać w ustawieniach.",
            PolishTransitHelp,
            "Na pierwszym przystanku otwórz drzwi. Hamuj tak, aby dźwięk peronu znalazł się dokładnie z boku. Po minięciu przystanku dźwięk się zmienia. Gdy wsiadanie się skończy, zapowiedz odjazd i zamknij drzwi. Aby dostać zapłatę, obsłuż oba przystanki końcowe i co najmniej 80 procent wymaganych przystanków.",
            "", "Postać i telefon",
            "W aplikacjach telefonu można przyjmować zamówienia oraz zdobywać pieniądze, doświadczenie i reputację. Głód, pragnienie i energia zmieniają się wraz z czasem gry. W bazie można spać, korzystać ze schowka i zadbać o samochód. Można wyznaczyć trasę do domu i pojechać tam samodzielnie. Powrót do bazy z menu jazdy zużywa czas i paliwo oraz pobiera należne opłaty drogowe. Mowę, dźwięk i ostrzeżenia zmienisz w ustawieniach.",
            "", "Radio",
            "Ctrl+R otwiera radio. Ctrl+Page Up i Ctrl+Page Down przechodzą do następnej i poprzedniej częstotliwości. Ctrl+Shift+R włącza i wyłącza radio. Ctrl+H sprawdza drogi i tory powyżej i poniżej. Słuchanie stacji wymaga połączenia z internetem."
        };
    }
}
