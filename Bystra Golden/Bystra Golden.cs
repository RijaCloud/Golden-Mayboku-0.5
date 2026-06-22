using System;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class BystraBot : Robot
    {
        [Parameter("Utiliser lot size", DefaultValue = true)]
        public bool UseLotSize { get; set; }

        [Parameter("Lot size", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double LotSize { get; set; }

        [Parameter("Volume (units)", DefaultValue = 1000, MinValue = 1)]
        public int VolumeInUnits { get; set; }

        [Parameter("RR cible", DefaultValue = 0.5, MinValue = 0.1, MaxValue = 5.0)]
        public double TargetRMultiple { get; set; }

        [Parameter("Spread max (pips)", DefaultValue = 3.0, MinValue = 0.0)]
        public double MaxSpreadPips { get; set; }

        [Parameter("Buffer SL (pips)", DefaultValue = 0.0, MinValue = 0.0)]
        public double StopLossBufferPips { get; set; }

        [Parameter("SL min (pips)", DefaultValue = 1.0, MinValue = 0.1)]
        public double MinStopLossPips { get; set; }

        [Parameter("SL max (pips)", DefaultValue = 80.0, MinValue = 0.5)]
        public double MaxStopLossPips { get; set; }

        [Parameter("Une seule position", DefaultValue = true)]
        public bool OnePositionMax { get; set; }

        [Parameter("Afficher signaux", DefaultValue = true)]
        public bool ShowSignalMarkers { get; set; }

        [Parameter("Debug", DefaultValue = true)]
        public bool DebugMode { get; set; }

        private const string BotLabel = "BystraEngulfing";

        protected override void OnStart()
        {
            Print("Bystra Golden - Engulfing only | Pending orders sur cloture engulfed | TP = 0.5R");
        }

        protected override void OnBarClosed()
        {
            if (Bars.Count < 3)
                return;

            if (OnePositionMax && HasManagedExposure())
                return;

            int engulfedIndex = Bars.Count - 2;
            int engulfingIndex = Bars.Count - 1;

            bool bullish = IsBullishEngulfing(engulfedIndex, engulfingIndex);
            bool bearish = IsBearishEngulfing(engulfedIndex, engulfingIndex);

            if (!bullish && !bearish)
                return;

            if (!HasAcceptableSpread())
                return;

            if (bullish)
            {
                DrawSignalMarker(true, engulfedIndex, engulfingIndex);
                PlaceBuyLimit(engulfedIndex, engulfingIndex);
                return;
            }

            DrawSignalMarker(false, engulfedIndex, engulfingIndex);
            PlaceSellLimit(engulfedIndex, engulfingIndex);
        }

        private bool IsBullishEngulfing(int engulfedIndex, int engulfingIndex)
        {
            double prevOpen = Bars.OpenPrices[engulfedIndex];
            double prevClose = Bars.ClosePrices[engulfedIndex];
            double currOpen = Bars.OpenPrices[engulfingIndex];
            double currClose = Bars.ClosePrices[engulfingIndex];

            bool prevBearish = prevClose < prevOpen;
            bool currBullish = currClose > currOpen;
            bool bodyEngulfs = currOpen <= prevClose && currClose >= prevOpen;

            if (DebugMode)
                Print($"Bullish engulfing check | prevBearish={prevBearish} | currBullish={currBullish} | bodyEngulfs={bodyEngulfs}");

            return prevBearish && currBullish && bodyEngulfs;
        }

        private bool IsBearishEngulfing(int engulfedIndex, int engulfingIndex)
        {
            double prevOpen = Bars.OpenPrices[engulfedIndex];
            double prevClose = Bars.ClosePrices[engulfedIndex];
            double currOpen = Bars.OpenPrices[engulfingIndex];
            double currClose = Bars.ClosePrices[engulfingIndex];

            bool prevBullish = prevClose > prevOpen;
            bool currBearish = currClose < currOpen;
            bool bodyEngulfs = currOpen >= prevClose && currClose <= prevOpen;

            if (DebugMode)
                Print($"Bearish engulfing check | prevBullish={prevBullish} | currBearish={currBearish} | bodyEngulfs={bodyEngulfs}");

            return prevBullish && currBearish && bodyEngulfs;
        }

        private void PlaceBuyLimit(int engulfedIndex, int engulfingIndex)
        {
            double entryPrice = Bars.ClosePrices[engulfedIndex];
            if (entryPrice >= Symbol.Ask)
            {
                if (DebugMode)
                    Print($"Buy limit ignore: prix invalide ({entryPrice:F2} >= ask {Symbol.Ask:F2})");
                return;
            }

            double stopPrice = Math.Min(Bars.LowPrices[engulfedIndex], Bars.LowPrices[engulfingIndex]) - (StopLossBufferPips * Symbol.PipSize);
            double slPips = (entryPrice - stopPrice) / Symbol.PipSize;

            if (!IsStopLossInRange(slPips))
                return;

            long volumeInUnits = GetTradeVolumeInUnits();
            if (volumeInUnits <= 0)
            {
                if (DebugMode)
                    Print("Volume invalide pour BUY");
                return;
            }

            double tpPips = slPips * TargetRMultiple;
            var result = PlaceLimitOrder(TradeType.Buy, SymbolName, volumeInUnits, entryPrice, BotLabel, slPips, tpPips);

            if (result.IsSuccessful)
                Print($"BUY LIMIT engulfing | Entry={entryPrice:F2} | SL={slPips:F1} pips | TP={tpPips:F1} pips ({TargetRMultiple}R) | Vol={volumeInUnits}");
            else
                Print($"Erreur BUY: {result.Error}");
        }

        private void PlaceSellLimit(int engulfedIndex, int engulfingIndex)
        {
            double entryPrice = Bars.ClosePrices[engulfedIndex];
            if (entryPrice <= Symbol.Bid)
            {
                if (DebugMode)
                    Print($"Sell limit ignore: prix invalide ({entryPrice:F2} <= bid {Symbol.Bid:F2})");
                return;
            }

            double stopPrice = Math.Max(Bars.HighPrices[engulfedIndex], Bars.HighPrices[engulfingIndex]) + (StopLossBufferPips * Symbol.PipSize);
            double slPips = (stopPrice - entryPrice) / Symbol.PipSize;

            if (!IsStopLossInRange(slPips))
                return;

            long volumeInUnits = GetTradeVolumeInUnits();
            if (volumeInUnits <= 0)
            {
                if (DebugMode)
                    Print("Volume invalide pour SELL");
                return;
            }

            double tpPips = slPips * TargetRMultiple;
            var result = PlaceLimitOrder(TradeType.Sell, SymbolName, volumeInUnits, entryPrice, BotLabel, slPips, tpPips);

            if (result.IsSuccessful)
                Print($"SELL LIMIT engulfing | Entry={entryPrice:F2} | SL={slPips:F1} pips | TP={tpPips:F1} pips ({TargetRMultiple}R) | Vol={volumeInUnits}");
            else
                Print($"Erreur SELL: {result.Error}");
        }

        private long GetTradeVolumeInUnits()
        {
            double rawVolume = UseLotSize ? Symbol.QuantityToVolumeInUnits(LotSize) : VolumeInUnits;
            long volumeInUnits = (long)Symbol.NormalizeVolumeInUnits(rawVolume, RoundingMode.ToNearest);
            volumeInUnits = (long)Symbol.NormalizeVolumeInUnits(volumeInUnits, RoundingMode.ToNearest);

            if (volumeInUnits < Symbol.VolumeInUnitsMin)
                volumeInUnits = (long)Symbol.VolumeInUnitsMin;

            return volumeInUnits;
        }

        private void DrawSignalMarker(bool isBuy, int engulfedIndex, int engulfingIndex)
        {
            if (!ShowSignalMarkers)
                return;

            string side = isBuy ? "BUY LMT" : "SELL LMT";
            string key = $"{side}_{Bars.OpenTimes[engulfingIndex]:yyyyMMddHHmmss}";
            double markerPrice = Bars.ClosePrices[engulfedIndex];

            Chart.DrawText(
                $"{key}_engulf",
                isBuy ? "ENG B" : "ENG S",
                Bars.OpenTimes[engulfingIndex],
                markerPrice,
                isBuy ? Color.Lime : Color.OrangeRed);
        }

        private bool HasManagedExposure()
        {
            if (Positions.FindAll(BotLabel, SymbolName).Length > 0)
                return true;

            foreach (var pendingOrder in PendingOrders)
            {
                if (pendingOrder.SymbolName == SymbolName && pendingOrder.Label == BotLabel)
                    return true;
            }

            return false;
        }

        private bool HasAcceptableSpread()
        {
            if (MaxSpreadPips <= 0)
                return true;

            double spreadPips = Symbol.Spread / Symbol.PipSize;
            bool accepted = spreadPips <= MaxSpreadPips;

            if (!accepted && DebugMode)
                Print($"Trade ignore: spread trop large ({spreadPips:F2} > {MaxSpreadPips:F2})");

            return accepted;
        }

        private bool IsStopLossInRange(double slPips)
        {
            bool inRange = slPips >= MinStopLossPips && slPips <= MaxStopLossPips;

            if (!inRange && DebugMode)
                Print($"Trade ignore: SL hors plage ({slPips:F2} pips)");

            return inRange;
        }

        protected override void OnStop()
        {
            Print("Bystra Golden arrete.");
        }
    }
}
