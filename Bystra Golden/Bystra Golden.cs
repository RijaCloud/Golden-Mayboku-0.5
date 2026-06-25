using System;
using System.Collections.Generic;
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

        [Parameter("Simuler couts backtest", DefaultValue = false)]
        public bool SimulateBacktestCosts { get; set; }

        [Parameter("Spread simule (pips)", DefaultValue = 7.0, MinValue = 0.0)]
        public double SimulatedSpreadPips { get; set; }

        [Parameter("Commission aller-retour (pips)", DefaultValue = 1.0, MinValue = 0.0)]
        public double SimulatedCommissionPips { get; set; }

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

        [Parameter("Swing Pivot Size", DefaultValue = 2, MinValue = 1, MaxValue = 10)]
        public int SwingPivotSize { get; set; }

        [Parameter("Debug", DefaultValue = true)]
        public bool DebugMode { get; set; }

        [Parameter("Debug Structure", DefaultValue = true)]
        public bool DebugStructure { get; set; }

        private const string BotLabel = "BystraEngulfing";

        private readonly List<PendingSignalSetup> _pendingSetups = new List<PendingSignalSetup>();
        private readonly List<EngulfingCandidate> _bullishCandidates = new List<EngulfingCandidate>();
        private readonly List<EngulfingCandidate> _bearishCandidates = new List<EngulfingCandidate>();

        private SwingPoint _lastSwingHigh;
        private SwingPoint _lastSwingLow;
        private int _lastProcessedPivotIndex = -1;
        private int _lastProcessedBullishBreakSwingIndex = -1;
        private int _lastProcessedBearishBreakSwingIndex = -1;

        private sealed class PendingSignalSetup
        {
            public TradeType TradeType { get; set; }
            public string Label { get; set; }
            public double EntryPrice { get; set; }
            public double StopPrice { get; set; }
            public DateTime SignalBarOpenTime { get; set; }
        }

        private sealed class SwingPoint
        {
            public int Index { get; set; }
            public double Price { get; set; }
            public DateTime OpenTime { get; set; }
            public bool IsHigh { get; set; }
        }

        private sealed class EngulfingCandidate
        {
            public TradeType TradeType { get; set; }
            public string Label { get; set; }
            public int EngulfedIndex { get; set; }
            public int EngulfingIndex { get; set; }
            public DateTime OpenTime { get; set; }
            public double BodyLow { get; set; }
            public double BodyHigh { get; set; }
            public double StopPrice { get; set; }
            public int TargetSwingIndex { get; set; }
            public double TargetSwingPrice { get; set; }
        }

        protected override void OnStart()
        {
            Print("Bystra Golden - BOS engulfing | zone mere uniquement");
            if (SimulateBacktestCosts)
                Print("Simulation couts activee | Spread={0} pips | Commission RT={1} pips", SimulatedSpreadPips, SimulatedCommissionPips);

            BootstrapSwings();
        }

        protected override void OnBar()
        {
            if (_pendingSetups.Count == 0)
                return;

            DateTime currentBarOpenTime = Bars.LastBar.OpenTime;

            for (int i = _pendingSetups.Count - 1; i >= 0; i--)
            {
                var setup = _pendingSetups[i];
                if (currentBarOpenTime <= setup.SignalBarOpenTime)
                    continue;

                if (OnePositionMax && HasManagedOpenPosition())
                {
                    if (DebugMode)
                        Print($"Setup ignore a l'ouverture: position deja ouverte | {setup.Label}");

                    _pendingSetups.RemoveAt(i);
                    continue;
                }

                if (HasSetupExposure(setup.Label))
                {
                    _pendingSetups.RemoveAt(i);
                    continue;
                }

                if (!HasAcceptableSpread())
                {
                    _pendingSetups.RemoveAt(i);
                    continue;
                }

                if (setup.TradeType == TradeType.Buy)
                    PlaceBuyLimit(setup);
                else
                    PlaceSellLimit(setup);

                _pendingSetups.RemoveAt(i);
            }
        }

        protected override void OnBarClosed()
        {
            if (Bars.Count < (SwingPivotSize * 2) + 3)
                return;

            UpdateConfirmedSwings();

            int engulfedIndex = Bars.Count - 2;
            int engulfingIndex = Bars.Count - 1;

            CaptureBullishCandidate(engulfedIndex, engulfingIndex);
            CaptureBearishCandidate(engulfedIndex, engulfingIndex);

            PromoteBullishMotherZone(engulfingIndex);
            PromoteBearishMotherZone(engulfingIndex);

            PruneCandidates(engulfingIndex);
        }

        private void BootstrapSwings()
        {
            int latestConfirmable = Bars.Count - SwingPivotSize - 1;
            if (latestConfirmable < SwingPivotSize)
                return;

            for (int index = SwingPivotSize; index <= latestConfirmable; index++)
            {
                RegisterSwingIfPivot(index);
                _lastProcessedPivotIndex = index;
            }
        }

        private void UpdateConfirmedSwings()
        {
            int latestConfirmable = Bars.Count - SwingPivotSize - 1;
            if (latestConfirmable < SwingPivotSize)
                return;

            int startIndex = Math.Max(SwingPivotSize, _lastProcessedPivotIndex + 1);
            for (int index = startIndex; index <= latestConfirmable; index++)
            {
                RegisterSwingIfPivot(index);
                _lastProcessedPivotIndex = index;
            }
        }

        private void RegisterSwingIfPivot(int index)
        {
            if (IsPivotHigh(index))
            {
                _lastSwingHigh = new SwingPoint
                {
                    Index = index,
                    Price = Bars.HighPrices[index],
                    OpenTime = Bars.OpenTimes[index],
                    IsHigh = true
                };

                if (DebugStructure)
                    Print($"Swing High detecte | Index={index} | Time={Bars.OpenTimes[index]:yyyy-MM-dd HH:mm:ss} | Price={Bars.HighPrices[index]:F2}");

                DrawSwingMarker(_lastSwingHigh);
            }

            if (IsPivotLow(index))
            {
                _lastSwingLow = new SwingPoint
                {
                    Index = index,
                    Price = Bars.LowPrices[index],
                    OpenTime = Bars.OpenTimes[index],
                    IsHigh = false
                };

                if (DebugStructure)
                    Print($"Swing Low detecte | Index={index} | Time={Bars.OpenTimes[index]:yyyy-MM-dd HH:mm:ss} | Price={Bars.LowPrices[index]:F2}");

                DrawSwingMarker(_lastSwingLow);
            }
        }

        private bool IsPivotHigh(int index)
        {
            double pivotPrice = Bars.HighPrices[index];
            for (int offset = 1; offset <= SwingPivotSize; offset++)
            {
                if (Bars.HighPrices[index - offset] >= pivotPrice || Bars.HighPrices[index + offset] > pivotPrice)
                    return false;
            }

            return true;
        }

        private bool IsPivotLow(int index)
        {
            double pivotPrice = Bars.LowPrices[index];
            for (int offset = 1; offset <= SwingPivotSize; offset++)
            {
                if (Bars.LowPrices[index - offset] <= pivotPrice || Bars.LowPrices[index + offset] < pivotPrice)
                    return false;
            }

            return true;
        }

        private void CaptureBullishCandidate(int engulfedIndex, int engulfingIndex)
        {
            if (_lastSwingHigh == null)
                return;

            if (!IsBullishEngulfing(engulfedIndex, engulfingIndex))
                return;

            var candidate = new EngulfingCandidate
            {
                TradeType = TradeType.Buy,
                Label = BuildSetupLabel(true, engulfingIndex),
                EngulfedIndex = engulfedIndex,
                EngulfingIndex = engulfingIndex,
                OpenTime = Bars.OpenTimes[engulfingIndex],
                BodyLow = Math.Min(Bars.OpenPrices[engulfingIndex], Bars.ClosePrices[engulfingIndex]),
                BodyHigh = Math.Max(Bars.OpenPrices[engulfingIndex], Bars.ClosePrices[engulfingIndex]),
                StopPrice = Math.Min(Bars.LowPrices[engulfedIndex], Bars.LowPrices[engulfingIndex]) - (StopLossBufferPips * Symbol.PipSize),
                TargetSwingIndex = _lastSwingHigh.Index,
                TargetSwingPrice = _lastSwingHigh.Price
            };

            _bullishCandidates.Add(candidate);

            if (DebugStructure)
                Print($"Bullish candidat | Label={candidate.Label} | TargetSwingHigh={candidate.TargetSwingPrice:F2} | Body=[{candidate.BodyLow:F2}-{candidate.BodyHigh:F2}]");
        }

        private void CaptureBearishCandidate(int engulfedIndex, int engulfingIndex)
        {
            if (_lastSwingLow == null)
                return;

            if (!IsBearishEngulfing(engulfedIndex, engulfingIndex))
                return;

            var candidate = new EngulfingCandidate
            {
                TradeType = TradeType.Sell,
                Label = BuildSetupLabel(false, engulfingIndex),
                EngulfedIndex = engulfedIndex,
                EngulfingIndex = engulfingIndex,
                OpenTime = Bars.OpenTimes[engulfingIndex],
                BodyLow = Math.Min(Bars.OpenPrices[engulfingIndex], Bars.ClosePrices[engulfingIndex]),
                BodyHigh = Math.Max(Bars.OpenPrices[engulfingIndex], Bars.ClosePrices[engulfingIndex]),
                StopPrice = Math.Max(Bars.HighPrices[engulfedIndex], Bars.HighPrices[engulfingIndex]) + (StopLossBufferPips * Symbol.PipSize),
                TargetSwingIndex = _lastSwingLow.Index,
                TargetSwingPrice = _lastSwingLow.Price
            };

            _bearishCandidates.Add(candidate);

            if (DebugStructure)
                Print($"Bearish candidat | Label={candidate.Label} | TargetSwingLow={candidate.TargetSwingPrice:F2} | Body=[{candidate.BodyLow:F2}-{candidate.BodyHigh:F2}]");
        }

        private void PromoteBullishMotherZone(int breakBarIndex)
        {
            if (_lastSwingHigh == null)
                return;

            if (breakBarIndex <= _lastSwingHigh.Index)
                return;

            if (Bars.ClosePrices[breakBarIndex] <= _lastSwingHigh.Price)
                return;

            if (_lastProcessedBullishBreakSwingIndex == _lastSwingHigh.Index)
                return;

            EngulfingCandidate selected = null;
            for (int i = _bullishCandidates.Count - 1; i >= 0; i--)
            {
                var candidate = _bullishCandidates[i];
                if (candidate.EngulfingIndex >= breakBarIndex)
                    continue;

                if (candidate.TargetSwingIndex != _lastSwingHigh.Index)
                    continue;

                selected = candidate;
                break;
            }

            _lastProcessedBullishBreakSwingIndex = _lastSwingHigh.Index;

            if (DebugStructure)
                Print($"Cassure bullish confirmee | BreakBar={Bars.OpenTimes[breakBarIndex]:yyyy-MM-dd HH:mm:ss} | SwingHigh={_lastSwingHigh.Price:F2}");

            if (selected == null)
                return;

            if (HasSetupExposure(selected.Label) || HasPendingSetup(selected.Label))
                return;

            QueueMotherZoneSetup(selected);
            DrawMotherZone(selected, breakBarIndex);
            _bullishCandidates.RemoveAll(candidate => candidate.TargetSwingIndex == _lastSwingHigh.Index);
        }

        private void PromoteBearishMotherZone(int breakBarIndex)
        {
            if (_lastSwingLow == null)
                return;

            if (breakBarIndex <= _lastSwingLow.Index)
                return;

            if (Bars.ClosePrices[breakBarIndex] >= _lastSwingLow.Price)
                return;

            if (_lastProcessedBearishBreakSwingIndex == _lastSwingLow.Index)
                return;

            EngulfingCandidate selected = null;
            for (int i = _bearishCandidates.Count - 1; i >= 0; i--)
            {
                var candidate = _bearishCandidates[i];
                if (candidate.EngulfingIndex >= breakBarIndex)
                    continue;

                if (candidate.TargetSwingIndex != _lastSwingLow.Index)
                    continue;

                selected = candidate;
                break;
            }

            _lastProcessedBearishBreakSwingIndex = _lastSwingLow.Index;

            if (DebugStructure)
                Print($"Cassure bearish confirmee | BreakBar={Bars.OpenTimes[breakBarIndex]:yyyy-MM-dd HH:mm:ss} | SwingLow={_lastSwingLow.Price:F2}");

            if (selected == null)
                return;

            if (HasSetupExposure(selected.Label) || HasPendingSetup(selected.Label))
                return;

            QueueMotherZoneSetup(selected);
            DrawMotherZone(selected, breakBarIndex);
            _bearishCandidates.RemoveAll(candidate => candidate.TargetSwingIndex == _lastSwingLow.Index);
        }

        private void QueueMotherZoneSetup(EngulfingCandidate candidate)
        {
            double entryPrice = candidate.TradeType == TradeType.Buy ? candidate.BodyHigh : candidate.BodyLow;

            _pendingSetups.Add(new PendingSignalSetup
            {
                TradeType = candidate.TradeType,
                Label = candidate.Label,
                EntryPrice = entryPrice,
                StopPrice = candidate.StopPrice,
                SignalBarOpenTime = Bars.OpenTimes[candidate.EngulfingIndex]
            });

            if (DebugMode)
            {
                Print(
                    $"{candidate.TradeType} zone mere valide | Label={candidate.Label} | Entry={entryPrice:F2} | Stop={candidate.StopPrice:F2} | CandidateTime={candidate.OpenTime:yyyy-MM-dd HH:mm:ss}");
            }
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

        private void PlaceBuyLimit(PendingSignalSetup setup)
        {
            double entryPrice = setup.EntryPrice;
            if (entryPrice >= Symbol.Ask)
            {
                if (DebugMode)
                    Print($"Buy limit ignore: prix invalide a l'ouverture ({entryPrice:F2} >= ask {Symbol.Ask:F2}) | {setup.Label}");
                return;
            }

            double rawSlPips = (entryPrice - setup.StopPrice) / Symbol.PipSize;
            double costPips = GetSimulatedCostPips();
            double slPips = rawSlPips + costPips;

            if (!IsStopLossInRange(slPips))
                return;

            long volumeInUnits = GetTradeVolumeInUnits();
            if (volumeInUnits <= 0)
            {
                if (DebugMode)
                    Print("Volume invalide pour BUY");
                return;
            }

            double tpPips = Math.Max(0.1, (rawSlPips * TargetRMultiple) - costPips);
            var result = PlaceLimitOrder(TradeType.Buy, SymbolName, volumeInUnits, entryPrice, setup.Label, slPips, tpPips);

            if (result.IsSuccessful)
                Print($"BUY LIMIT zone mere | Label={setup.Label} | Entry={entryPrice:F2} | SL={slPips:F1} pips | TP={tpPips:F1} pips ({TargetRMultiple}R) | Cout={costPips:F1} pips | Vol={volumeInUnits}");
            else
                Print($"Erreur BUY: {result.Error}");
        }

        private void PlaceSellLimit(PendingSignalSetup setup)
        {
            double entryPrice = setup.EntryPrice;
            if (entryPrice <= Symbol.Bid)
            {
                if (DebugMode)
                    Print($"Sell limit ignore: prix invalide a l'ouverture ({entryPrice:F2} <= bid {Symbol.Bid:F2}) | {setup.Label}");
                return;
            }

            double rawSlPips = (setup.StopPrice - entryPrice) / Symbol.PipSize;
            double costPips = GetSimulatedCostPips();
            double slPips = rawSlPips + costPips;

            if (!IsStopLossInRange(slPips))
                return;

            long volumeInUnits = GetTradeVolumeInUnits();
            if (volumeInUnits <= 0)
            {
                if (DebugMode)
                    Print("Volume invalide pour SELL");
                return;
            }

            double tpPips = Math.Max(0.1, (rawSlPips * TargetRMultiple) - costPips);
            var result = PlaceLimitOrder(TradeType.Sell, SymbolName, volumeInUnits, entryPrice, setup.Label, slPips, tpPips);

            if (result.IsSuccessful)
                Print($"SELL LIMIT zone mere | Label={setup.Label} | Entry={entryPrice:F2} | SL={slPips:F1} pips | TP={tpPips:F1} pips ({TargetRMultiple}R) | Cout={costPips:F1} pips | Vol={volumeInUnits}");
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

        private void DrawSwingMarker(SwingPoint swing)
        {
            if (!ShowSignalMarkers)
                return;

            string key = $"SW_{(swing.IsHigh ? "H" : "L")}_{swing.OpenTime:yyyyMMddHHmmss}";
            Chart.DrawIcon(
                key,
                swing.IsHigh ? ChartIconType.DownArrow : ChartIconType.UpArrow,
                Bars.OpenTimes[swing.Index],
                swing.Price,
                swing.IsHigh ? Color.OrangeRed : Color.Lime);
        }

        private void DrawMotherZone(EngulfingCandidate candidate, int breakBarIndex)
        {
            if (!ShowSignalMarkers)
                return;

            string key = $"MZ_{candidate.Label}";
            Color color = candidate.TradeType == TradeType.Buy ? Color.Lime : Color.OrangeRed;

            Chart.DrawRectangle(
                $"{key}_zone",
                Bars.OpenTimes[candidate.EngulfedIndex],
                candidate.BodyHigh,
                Bars.OpenTimes[Math.Min(Bars.Count - 1, breakBarIndex + 8)],
                candidate.BodyLow,
                Color.FromArgb(35, color.R, color.G, color.B));

            Chart.DrawVerticalLine(
                $"{key}_break",
                Bars.OpenTimes[breakBarIndex],
                color,
                2,
                LineStyle.Solid);

            Chart.DrawText(
                $"{key}_label",
                candidate.TradeType == TradeType.Buy ? "BOS BUY" : "BOS SELL",
                Bars.OpenTimes[candidate.EngulfingIndex],
                candidate.TradeType == TradeType.Buy ? candidate.BodyHigh : candidate.BodyLow,
                color);
        }

        private bool HasManagedOpenPosition()
        {
            foreach (var position in Positions)
            {
                if (position.SymbolName == SymbolName && position.Label.StartsWith(BotLabel))
                    return true;
            }

            return false;
        }

        private bool HasSetupExposure(string setupLabel)
        {
            foreach (var position in Positions)
            {
                if (position.SymbolName == SymbolName && position.Label == setupLabel)
                    return true;
            }

            foreach (var pendingOrder in PendingOrders)
            {
                if (pendingOrder.SymbolName == SymbolName && pendingOrder.Label == setupLabel)
                    return true;
            }

            return false;
        }

        private bool HasPendingSetup(string setupLabel)
        {
            foreach (var setup in _pendingSetups)
            {
                if (setup.Label == setupLabel)
                    return true;
            }

            return false;
        }

        private string BuildSetupLabel(bool isBuy, int engulfingIndex)
        {
            string side = isBuy ? "B" : "S";
            return $"{BotLabel}_{side}_{Bars.OpenTimes[engulfingIndex]:yyyyMMddHHmmss}";
        }

        private bool HasAcceptableSpread()
        {
            if (MaxSpreadPips <= 0)
                return true;

            double spreadPips = SimulateBacktestCosts ? SimulatedSpreadPips : Symbol.Spread / Symbol.PipSize;
            bool accepted = spreadPips <= MaxSpreadPips;

            if (!accepted && DebugMode)
                Print($"Trade ignore: spread trop large ({spreadPips:F2} > {MaxSpreadPips:F2})");

            return accepted;
        }

        private double GetSimulatedCostPips()
        {
            if (!SimulateBacktestCosts)
                return 0;

            return SimulatedSpreadPips + SimulatedCommissionPips;
        }

        private bool IsStopLossInRange(double slPips)
        {
            bool inRange = slPips >= MinStopLossPips && slPips <= MaxStopLossPips;

            if (!inRange && DebugMode)
                Print($"Trade ignore: SL hors plage ({slPips:F2} pips)");

            return inRange;
        }

        private void PruneCandidates(int currentIndex)
        {
            int keepFromIndex = Math.Max(0, currentIndex - 200);
            _bullishCandidates.RemoveAll(candidate => candidate.EngulfingIndex < keepFromIndex);
            _bearishCandidates.RemoveAll(candidate => candidate.EngulfingIndex < keepFromIndex);
        }

        protected override void OnStop()
        {
            Print("Bystra Golden arrete.");
        }
    }
}
