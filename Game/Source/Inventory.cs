using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AudioDrive {
    enum ItemKind { HotDog, Coffee, ChildSeat, BeltPlug, FuelCan, RadarDetector }
    sealed class InventoryItem {
        public ItemKind Kind {get;set;}
        public int FuelTenths {get;set;}
        public FuelKind FuelType {get;set;}
        internal const int CanCapacity=200;
        internal string Label {
            get {
                string name=InterfaceText.Translate(InventoryRules.Name(Kind));
                if(Kind!=ItemKind.FuelCan) return name;
                string fuel=FuelTenths>0 ? ", "+InterfaceText.Translate(FuelPrices.Name(FuelType)) : "";
                return name+GameLanguage.Text($". {FuelTenths/10.0:0.#} из {CanCapacity/10} л",
                    $". {FuelTenths/10.0:0.#} of {CanCapacity/10} liters",$". {FuelTenths/10.0:0.#} z {CanCapacity/10} l")+fuel;
            }
        }
    }
    static class InventoryRules {
        internal static readonly ItemKind[] ShopItems={ItemKind.ChildSeat,ItemKind.BeltPlug,ItemKind.FuelCan,ItemKind.RadarDetector};
        internal static readonly ItemKind[] FuelItems={ItemKind.HotDog,ItemKind.Coffee};
        internal static string Name(ItemKind kind) => InterfaceText.Translate(ItemName(kind));
        static string ItemName(ItemKind kind) {
            switch(kind) {
                case ItemKind.HotDog: return "Хот-дог";
                case ItemKind.Coffee: return "Кофе";
                case ItemKind.ChildSeat: return "Детское кресло";
                case ItemKind.BeltPlug: return "Заглушка ремня безопасности";
                case ItemKind.FuelCan: return "Топливная канистра";
                case ItemKind.RadarDetector: return "Радар-детектор";
                default: return "Неизвестный предмет";
            }
        }
        internal static string Description(ItemKind kind) => InterfaceText.Translate(ItemDescription(kind));
        static string ItemDescription(ItemKind kind) {
            switch(kind) {
                case ItemKind.HotDog: return "Снижает голод на 15 процентных пунктов, до минимальных 20 процентов.";
                case ItemKind.Coffee: return "Снижает жажду на 15 процентных пунктов, до минимальных 20 процентов.";
                case ItemKind.ChildSeat: return "Необходимо для заказов такси с детьми. Устанавливается в автомобиль перед посадкой пассажира.";
                case ItemKind.BeltPlug: return "Отключает сигнал отстёгнутого ремня. Чтобы пристегнуться, заглушку нужно снять.";
                case ItemKind.FuelCan: return "Вмещает до 20 литров топлива. Заполняется на заправке. Можно доливать топливо в бак.";
                case ItemKind.RadarDetector: return "Предупреждает о камерах контроля скорости на дороге впереди за километр.";
                default: return "";
            }
        }
        internal static int PriceCents(ItemKind kind) {
            switch(kind) {
                case ItemKind.HotDog: return 300;
                case ItemKind.Coffee: return 250;
                case ItemKind.ChildSeat: return 8000;
                case ItemKind.BeltPlug: return 3000;
                case ItemKind.FuelCan: return 5000;
                case ItemKind.RadarDetector: return 15000;
                default: throw new ArgumentOutOfRangeException("kind");
            }
        }
        internal static bool Accessory(ItemKind kind) {
            return kind==ItemKind.ChildSeat || kind==ItemKind.BeltPlug || kind==ItemKind.RadarDetector;
        }
        internal static bool HasChildSeat(DriverProfile driver,Drive car) {
            return car.Accessories.Contains(ItemKind.ChildSeat) || driver.Inventory.Any(item=>item.Kind==ItemKind.ChildSeat);
        }
        internal static BigInteger Price(GameCurrencies money,string country,string currency,ItemKind kind,int count) {
            var category=kind==ItemKind.HotDog || kind==ItemKind.Coffee ? EconomyCategory.Food : EconomyCategory.Accessories;
            return money.Price(country,currency,category,(BigInteger)PriceCents(kind)*count);
        }
        internal static bool Buy(DriverProfile driver,GameCurrencies money,string currency,ItemKind kind,int count,Action save,string country="US",int discount=0) {
            if(count<=0 || count>driver.InventoryCapacity-driver.Inventory.Count) return false;
            BigInteger price=Skills.Discount(Price(money,country,currency,kind,count),discount);
            if(!money.Debit(driver,currency,price)) return false;
            var items=Enumerable.Range(0,count).Select(_=>new InventoryItem {Kind=kind}).ToArray();
            driver.Inventory.AddRange(items);
            try { save(); }
            catch { foreach(var item in items) driver.Inventory.Remove(item); money.Credit(driver,currency,price); throw; }
            return true;
        }
        internal static bool Transfer(List<InventoryItem> from,List<InventoryItem> to,int capacity,InventoryItem item,Action save) {
            int index=from.IndexOf(item);
            if(index<0 || to.Count>=capacity) return false;
            from.RemoveAt(index); to.Add(item);
            try { save(); }
            catch { to.Remove(item); from.Insert(index,item); throw; }
            return true;
        }
        internal static bool Eat(DriverProfile driver,List<InventoryItem> from,InventoryItem item,Action save) {
            int index=from.IndexOf(item);
            if(index<0 || item.Kind!=ItemKind.HotDog && item.Kind!=ItemKind.Coffee) return false;
            var old=driver.CurrentNeeds;
            double current=item.Kind==ItemKind.HotDog ? old.Hunger : old.Thirst;
            if(current<=20) return false;
            var needs=new DriverNeeds {Hunger=old.Hunger,Thirst=old.Thirst,Alertness=old.Alertness};
            if(item.Kind==ItemKind.HotDog) needs.Hunger=Math.Max(20,current-15);
            else needs.Thirst=Math.Max(20,current-15);
            from.RemoveAt(index); driver.Needs=needs;
            try { save(); }
            catch { driver.Needs=old; from.Insert(index,item); throw; }
            return true;
        }
        internal static bool Install(DriverProfile driver,Drive car,InventoryItem item,Action save) {
            int index=driver.Inventory.IndexOf(item);
            if(index<0 || car.Speed>0.1 || !Accessory(item.Kind) || car.Accessories.Contains(item.Kind) ||
                item.Kind==ItemKind.BeltPlug && car.SeatBeltFastened) return false;
            driver.Inventory.RemoveAt(index); car.Accessories.Add(item.Kind);
            try { save(); }
            catch { car.Accessories.Remove(item.Kind); driver.Inventory.Insert(index,item); throw; }
            return true;
        }
        internal static bool Remove(DriverProfile driver,Drive car,ItemKind kind,Action save) {
            if(car.Speed>0.1 || driver.Inventory.Count>=driver.InventoryCapacity || !car.Accessories.Contains(kind) ||
                kind==ItemKind.ChildSeat && driver.TaxiOrder!=null && driver.TaxiOrder.Tariff==TaxiTariff.Child && driver.TaxiOrder.OnBoard) return false;
            var item=new InventoryItem {Kind=kind};
            car.Accessories.Remove(kind); driver.Inventory.Add(item);
            try { save(); }
            catch { driver.Inventory.Remove(item); car.Accessories.Add(kind); throw; }
            return true;
        }
        internal static int FuelRoom(Drive car) { return Math.Max(0,(int)Math.Floor((car.Vehicle.TankLiters-car.FuelLiters)*10+1e-8)); }
        internal static bool Pour(DriverProfile driver,Drive car,InventoryItem item,int tenths,Action save) {
            if(!driver.Inventory.Contains(item) || item.Kind!=ItemKind.FuelCan || car.Speed>0.1 || tenths<=0 ||
                tenths>item.FuelTenths || tenths>FuelRoom(car) || !FuelPrices.Compatible(car.Vehicle.RequiredFuel,item.FuelType)) return false;
            double fuel=car.FuelLiters;
            if(!car.AddFuel(item.FuelType,tenths/10.0)) return false;
            item.FuelTenths-=tenths;
            try { save(); }
            catch { item.FuelTenths+=tenths; car.RestoreFuel(fuel); throw; }
            return true;
        }
        internal static bool Fill(DriverProfile driver,GameCurrencies money,string currency,InventoryItem item,FuelKind kind,int tenths,BigInteger price,Action save) {
            if(!driver.Inventory.Contains(item) || item.Kind!=ItemKind.FuelCan || tenths<=0 ||
                tenths>InventoryItem.CanCapacity-item.FuelTenths || item.FuelTenths>0 && item.FuelType!=kind || price<=0) return false;
            if(!money.Debit(driver,currency,price)) return false;
            var oldType=item.FuelType;
            item.FuelType=kind; item.FuelTenths+=tenths;
            try { save(); }
            catch { item.FuelTenths-=tenths; item.FuelType=oldType; money.Credit(driver,currency,price); throw; }
            return true;
        }
    }
}
