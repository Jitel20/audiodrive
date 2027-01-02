using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AudioDrive {
    sealed partial class GameWindow {
        void OpenInventoryShortcut(bool accessories) {
            OpenTripApp(()=>{
                if(accessories) ShowAccessories(); else ShowInventory(false);
                return Task.FromResult(0);
            });
        }
        void ItemSpeech(string message) {
            if(!speech.SayNvda(message,true)) SpeakStatus(message,SpeechGroup.Requested);
        }
        string AccessoriesStatus() {
            return car.Accessories.Count==0 ? "Аксессуары не установлены." :
                GameLanguage.Text("Установлены: ","Installed: ")+
                string.Join(", ",car.Accessories.Select(kind=>InterfaceText.Translate(InventoryRules.Name(kind))))+".";
        }
        void ShowAccessories() {
            var driver=TaxiDriver;
            if(driver==null) { ShowResult("Аксессуары доступны в поездке за персонажа."); return; }
            while(true) {
                var installed=car.Accessories.ToArray();
                var items=installed.Select(InventoryRules.Name).Concat(new[]{"Открыть инвентарь","Назад"}).ToArray();
                int selected=ChoiceScreen.Choose(ActiveScreen,AccessoriesStatus(),items);
                if(selected<0 || selected==items.Length-1) return;
                if(selected==installed.Length) { ShowInventory(false); continue; }
                var kind=installed[selected];
                int action=ChoiceScreen.Choose(ActiveScreen,InventoryRules.Name(kind)+". "+InventoryRules.Description(kind),
                    "Снять в инвентарь","Назад");
                if(action!=0) continue;
                if(car.Speed>0.1) { ShowResult("Сначала остановитесь."); continue; }
                if(driver.Inventory.Count>=driver.InventoryCapacity) { ShowResult("Нет свободной ячейки в инвентаре."); continue; }
                if(!InventoryRules.Remove(driver,car,kind,SaveTripTime)) { ShowResult("Нельзя снять кресло во время перевозки пассажира с ребёнком."); continue; }
                sound.Play(Cue.ItemMove);
                ShowResult("Аксессуар снят в инвентарь.");
            }
        }
        void ShowInventory(bool storage) {
            var driver=TaxiDriver;
            if(driver==null) { ShowResult("Инвентарь доступен в поездке за персонажа."); return; }
            if(storage && (!BaseNearby() || car.Speed>0.1)) { ShowResult("Хранилище доступно на базе."); return; }
            var rental=LocalStorageRental();
            var localStorage=rental==null ? driver.Storage : rental.Storage;
            int storageCapacity=rental==null ? driver.StorageCapacity : 10;
            var items=storage ? localStorage : driver.Inventory;
            int capacity=storage ? storageCapacity : driver.InventoryCapacity;
            int selected=0;
            while(true) {
                string title=InterfaceText.Translate(storage ? "Хранилище" : "Инвентарь")+
                    GameLanguage.Text($". Занято {items.Count} из {capacity} ячеек.",$". {items.Count} of {capacity} slots used.");
                var rows=Enumerable.Range(0,capacity).Select(i=>GameLanguage.Text("Ячейка ","Slot ")+(i+1)+". "+
                    (i<items.Count ? items[i].Label : GameLanguage.Text("Пусто","Empty"))).Concat(new[]{"Назад"}).ToArray();
                bool quick=false;
                int quickIndex=-1;
                ChoiceScreen screen=null;
                using(screen=new ChoiceScreen(title,rows,selected,ActiveScreen as IMenuSound,shortcut:(index,key)=>{
                    if(key==Keys.D) {
                        if(index<items.Count) ItemSpeech(items[index].Label+". "+InventoryRules.Description(items[index].Kind)+TripWarnings.CanInfo(items[index],car));
                        else if(index<capacity) ItemSpeech("Ячейка пуста.");
                        return true;
                    }
                    if(key==(Keys.Control|Keys.Enter)) {
                        if(index<items.Count) { quick=true; quickIndex=index; screen.DialogResult=DialogResult.OK; }
                        return true;
                    }
                    return false;
                })) {
                    if(screen.ShowDialog(ActiveScreen)!=DialogResult.OK) return;
                    selected=quick ? quickIndex : screen.Choice;
                }
                if(selected<0 || selected>=capacity) return;
                if(selected>=items.Count) continue;
                var item=items[selected];
                if(quick) {
                    string warning=TripWarnings.SmallSnack(driver.CurrentNeeds,item.Kind);
                    if(warning=="" || ChoiceScreen.Choose(ActiveScreen,warning,"Назад",GameLanguage.Text("Всё равно использовать","Use anyway"))==1)
                        UseInventoryItem(driver,items,item,storage);
                    continue;
                }
                var actions=new List<string>();
                bool canUse=item.Kind==ItemKind.HotDog || item.Kind==ItemKind.Coffee ||
                    !storage && (InventoryRules.Accessory(item.Kind) || item.Kind==ItemKind.FuelCan);
                if(canUse) actions.Add(InventoryRules.Accessory(item.Kind) ? "Установить в автомобиль" :
                    item.Kind==ItemKind.FuelCan ? "Долить топливо в бак" : "Употребить");
                bool canMove=storage || !reclaimRental && BaseNearby() && car.Speed<=0.1;
                if(canMove) actions.Add(storage ? "Забрать в инвентарь" : "Переложить в хранилище");
                actions.Add("Назад");
                int choice=ChoiceScreen.Choose(ActiveScreen,item.Label+". "+InventoryRules.Description(item.Kind)+TripWarnings.CanInfo(item,car),actions.ToArray());
                if(choice<0 || choice==actions.Count-1) continue;
                if(canUse && choice==0) { UseInventoryItem(driver,items,item,storage); continue; }
                var destination=storage ? driver.Inventory : localStorage;
                if(!InventoryRules.Transfer(items,destination,storage ? driver.InventoryCapacity : storageCapacity,item,SaveTripTime))
                    ShowResult("Нет свободной ячейки.");
                else { sound.Play(Cue.ItemMove); ShowResult("Предмет перемещён."); }
            }
        }
        void UseInventoryItem(DriverProfile driver,List<InventoryItem> items,InventoryItem item,bool storage) {
            if(item.Kind==ItemKind.HotDog || item.Kind==ItemKind.Coffee) {
                bool eaten=InventoryRules.Eat(driver,items,item,SaveTripTime);
                if(eaten) {
                    if(item.Kind==ItemKind.HotDog) sound.Play(Cue.ItemMove);
                    sound.Play(item.Kind==ItemKind.HotDog ? Cue.Eat : Cue.Drink,delayMs:item.Kind==ItemKind.HotDog ? 850 : 0);
                }
                ShowResult(eaten ? GameLanguage.Text("Предмет употреблён. ","Item consumed. ")+driver.CurrentNeeds.Describe() : "Потребность уже не превышает 20 процентов.");
                return;
            }
            if(storage) { ShowResult("Сначала заберите предмет в инвентарь."); return; }
            if(car.Speed>0.1) { ShowResult("Сначала остановитесь."); return; }
            if(InventoryRules.Accessory(item.Kind)) {
                if(car.Accessories.Contains(item.Kind)) { ShowResult("Такой аксессуар уже установлен."); return; }
                if(item.Kind==ItemKind.BeltPlug && car.SeatBeltFastened) { ShowResult("Сначала отстегните ремень."); return; }
                if(InventoryRules.Install(driver,car,item,SaveTripTime)) {
                    sound.Play(Cue.ItemMove); ShowResult("Аксессуар установлен.");
                }
                return;
            }
            if(item.Kind!=ItemKind.FuelCan) return;
            if(item.FuelTenths>0 && !FuelPrices.Compatible(car.Vehicle.RequiredFuel,item.FuelType)) { ShowResult("Топливо в канистре не подходит автомобилю."); return; }
            int max=Math.Min(item.FuelTenths,InventoryRules.FuelRoom(car));
            if(max<=0) { ShowResult(item.FuelTenths==0 ? "Канистра пуста." : "В баке нет места для топлива."); return; }
            using var parked=sound.Radio.LeaveVehicle();
            int amount=AskFuelAmount("Долить в бак",max);
            if(amount>0 && InventoryRules.Pour(driver,car,item,amount,SaveTripTime)) {
                sound.Play(Cue.FuelFill);
                ShowResult(GameLanguage.Text("Долито ","Added ")+(amount/10.0).ToString("0.#")+GameLanguage.Text(" л. "," liters. ")+FuelStatus());
            }
        }
        int AskFuelAmount(string action,int max) {
            using(var dialog=new Form {Text=Program.GameName,AccessibleRole=AccessibleRole.Window,Width=500,Height=130,StartPosition=FormStartPosition.CenterParent})
            using(var input=new TextBox {Dock=DockStyle.Top,AccessibleName=InterfaceText.Translate(action)+GameLanguage.Text(
                $". Введите литры от 0,1 до {max/10.0:0.#}",$". Enter liters from 0.1 to {max/10.0:0.#}")})
            using(var ok=new Button {Text=GameLanguage.Text("Продолжить","Continue"),Dock=DockStyle.Bottom,DialogResult=DialogResult.OK})
            using(var cancel=new Button {Text=GameLanguage.Text("Назад","Back"),Dock=DockStyle.Bottom,DialogResult=DialogResult.Cancel}) {
                dialog.Controls.Add(input); dialog.Controls.Add(ok); dialog.Controls.Add(cancel);
                dialog.AcceptButton=ok; dialog.CancelButton=cancel;
                dialog.ActiveControl=input; input.Text=(max/10.0).ToString("0.#"); input.SelectAll();
                if(dialog.ShowDialog(ActiveScreen)!=DialogResult.OK) return 0;
                decimal liters;
                if(decimal.TryParse(input.Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out liters) &&
                    liters>=0.1m && liters<=max/10m && liters*10==decimal.Truncate(liters*10)) return (int)(liters*10);
                ShowResult("Введите допустимое количество с точностью до 0,1 литра.");
                return 0;
            }
        }
        string BuyItemsAt(Spot point,ItemKind[] catalog) {
            var driver=TaxiDriver;
            if(driver==null) return "Покупки доступны в поездке за персонажа.";
            string country,currency;
            if(!PointCurrency(point,out country,out currency)) return "По карте не удалось определить валюту магазина.";
            int discount=VisitDiscount(point,SkillKind.Trade);
            while(true) {
                int free=driver.InventoryCapacity-driver.Inventory.Count;
                if(free<=0) return "Инвентарь заполнен.";
                var choices=catalog.Select(kind=>InventoryRules.Name(kind)+". "+money.DescribeAmount(currency,
                    Skills.Discount(InventoryRules.Price(money,country,currency,kind,1),discount))).Concat(new[]{"Назад"}).ToArray();
                int picked=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Покупки. Свободно ","Purchases. Available slots: ")+free+GameLanguage.Text(" ячеек."," slots.")+DiscountLabel(discount),choices);
                if(picked<0 || picked>=catalog.Length) return null;
                var item=catalog[picked];
                int quantity=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Количество. ","Quantity. ")+InventoryRules.Name(item),
                    Enumerable.Range(1,free).Select(n=>n+GameLanguage.Text(" шт."," units")).Concat(new[]{"Назад"}).ToArray());
                if(quantity<0 || quantity>=free) continue;
                int count=quantity+1;
                var price=Skills.Discount(InventoryRules.Price(money,country,currency,item,count),discount);
                if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Купить ","Buy ")+count+GameLanguage.Text(" шт. "," units of ")+InventoryRules.Name(item)+GameLanguage.Text(". Стоимость ",". Cost: ")+money.DescribeAmount(currency,price)+".",
                    "Назад","Купить")!=1) continue;
                if(!InventoryRules.Buy(driver,money,currency,item,count,SaveTripTime,country,discount)) { ShowResult("Недостаточно средств или свободных ячеек."); continue; }
                sound.Play(Cue.Cash);
                sound.Play(item==ItemKind.Coffee ? Cue.Coffee : Cue.ItemMove,delayMs:1000);
                ShowResult("Покупка выполнена. Предметы в инвентаре.");
            }
        }
        string FillCanisterAt(Spot point) {
            var driver=TaxiDriver;
            if(driver==null) return "Канистры доступны в поездке за персонажа.";
            var cans=driver.Inventory.Where(item=>item.Kind==ItemKind.FuelCan && item.FuelTenths<InventoryItem.CanCapacity).ToArray();
            if(cans.Length==0) return "В инвентаре нет канистры со свободным объёмом.";
            string country,currency;
            if(!PointCurrency(point,out country,out currency)) return "По карте не удалось определить валюту заправки.";
            int choice=ChoiceScreen.Choose(ActiveScreen,"Выберите канистру",cans.Select(item=>item.Label).Concat(new[]{"Назад"}).ToArray());
            if(choice<0 || choice>=cans.Length) return null;
            var can=cans[choice];
            int discount=VisitDiscount(point,SkillKind.Trade);
            var fuel=ChooseFuel(point,country,currency,discount);
            if(!fuel.HasValue) return null;
            if(can.FuelTenths>0 && can.FuelType!=fuel.Value) return "В канистре уже находится другой вид топлива.";
            int amount=(int)Math.Round(ChooseFuelVolume((InventoryItem.CanCapacity-can.FuelTenths)/10.0,"Заполнить канистру полностью")*10);
            if(amount<=0) return null;
            var price=Skills.Discount(FuelMarket.Cost(money,country,currency,fuel.Value,amount/10.0),discount);
            if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Залить ","Fill with ")+(amount/10.0).ToString("0.#")+GameLanguage.Text(" л "," liters of ")+FuelPrices.Name(fuel.Value)+GameLanguage.Text(". Стоимость ",". Cost: ")+money.DescribeAmount(currency,price)+"."+DiscountLabel(discount),
                "Назад","Оплатить")!=1) return null;
            if(!InventoryRules.Fill(driver,money,currency,can,fuel.Value,amount,price,SaveTripTime)) return "Недостаточно средств.";
            sound.Play(Cue.FuelFill);
            sound.Play(Cue.Cash,delayMs:1800);
            return GameLanguage.Text("Канистра заполнена. ","Fuel can filled. ")+can.Label+".";
        }
        string InteractAt(Spot point) {
            // A lay-by is the one point where the driver sleeps inside the car.
            bool inCar=RoadRest.Bay(point);
            using var visit=inCar ? null : sound.Radio.LeaveVehicle();
            var labels=new List<string>();
            var actions=new List<Func<string>>();
            var scenes=new List<IndoorSound>();
            Action<string,Func<string>,IndoorSound> add=(label,action,scene)=>{ labels.Add(label); actions.Add(action); scenes.Add(scene); };
            if(RoadRest.Label(point.Tags)!="") add(RoadRest.Bay(point) ? "Поспать в машине" : "Отдохнуть",()=>RestAt(point),IndoorSound.None);
            if(Lodging.Matches(point)) add("Аренда и жильё",()=>RentalAt(point),IndoorSound.None);
            if(PointInteraction.ExchangePoint(point)) add("Обмен валют",()=>ExchangeAt(point),IndoorSound.Bank);
            if(PointInteraction.FuelStation(point)) {
                add("Заправить бак",()=>RefuelAt(point),IndoorSound.None);
                add("Купить хот-доги и кофе",()=>BuyItemsAt(point,InventoryRules.FuelItems),IndoorSound.Shop);
                add("Заполнить канистру",()=>FillCanisterAt(point),IndoorSound.None);
            }
            if(PointInteraction.AppearanceService(point)) add("Привести автомобиль в порядок",()=>RestoreAppearanceAt(point),IndoorSound.None);
            if(PointInteraction.CanEat(point,tripTime.Now)) add("Поесть",()=>EatAt(point),IndoorSound.Cafe);
            if(PermitPlaces.Government(point)) {
                add("Получить разрешение на работу",()=>PermitAt(point,CountryStatus.Work),IndoorSound.Bank);
                add("Получить вид на жительство",()=>PermitAt(point,CountryStatus.Residence),IndoorSound.Bank);
                add("Получить гражданство",()=>PermitAt(point,CountryStatus.Citizen),IndoorSound.Bank);
            }
            if(PermitPlaces.ForeignMinistry(point)) add("Получить гостевой статус в другой стране",()=>PermitAt(point,CountryStatus.Guest),IndoorSound.Bank);
            if(PermitPlaces.DiplomaticCountry(point)!=null) add("Получить гостевой статус в представляемой стране",()=>PermitAt(point,CountryStatus.Guest,true),IndoorSound.Bank);
            if(PointInteraction.Shop(point)) add("Купить предметы",()=>BuyItemsAt(point,InventoryRules.ShopItems),IndoorSound.Shop);
            var learning=Skills.Classify(point);
            if(learning!=LearningPlace.None) add(learning==LearningPlace.Library ? "Посетить библиотеку" : "Посетить учебное заведение",()=>LearningAt(point,learning),IndoorSound.Home);
            if(actions.Count==0) return MapLocation.Tag(point.Tags,"amenity")=="ferry_terminal" ? "Подъедьте к месту посадки парома по автомобильной дороге и нажмите F11." : null;
            int choice=actions.Count==1 ? 0 : ChoiceScreen.Choose(ActiveScreen,point.DisplayName,labels.Concat(new[]{"Назад"}).ToArray());
            if(choice<0 || choice>=actions.Count) return null;
            using var service=inCar && choice!=0 ? sound.Radio.LeaveVehicle() : null;
            sound.Indoor=scenes[choice];
            if(sound.Indoor==IndoorSound.Shop) sound.Play(Cue.ShopDoor);
            else if(sound.Indoor!=IndoorSound.None) sound.Play(Cue.HomeDoor);
            try { return actions[choice](); }
            finally { sound.Indoor=IndoorSound.None; }
        }
    }
}
