using System;
using System.Collections.Generic;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class BystraBot : Robot
    {
        #region Paramètres du Bot

        [Parameter("Volume (Lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double Volume { get; set; }

        [Parameter("Use Dynamic SL", DefaultValue = true)]
        public bool UseDynamicSL { get; set; }

        [Parameter("Stop Loss (Pips)", DefaultValue = 700, MinValue = 100)]
        public int StopLossPips { get; set; }

        [Parameter("Take Profit (Pips)", DefaultValue = 500, MinValue = 50)]
        public int TakeProfitPips { get; set; }

        [Parameter("Max SL Distance (Pips)", DefaultValue = 350, MinValue = 50, MaxValue = 1000)]
        public int MaxSLDistance { get; set; }

        [Parameter("Daily Profit Target ($)", DefaultValue = 15, MinValue = 5, MaxValue = 1000)]
        public double DailyProfitTarget { get; set; }

        [Parameter("Daily Loss Limit ($)", DefaultValue = 10, MinValue = 5, MaxValue = 500)]
        public double DailyLossLimit { get; set; }


        [Parameter("Trend Analysis Bars", DefaultValue = 20, MinValue = 10, MaxValue = 50)]
        public int TrendAnalysisBars { get; set; }

        [Parameter("Enable Trend Filter", DefaultValue = true)]
        public bool EnableTrendFilter { get; set; }

        [Parameter("Enable Asian Session Filter", DefaultValue = true)]
        public bool EnableAsianSessionFilter { get; set; }


        [Parameter("Activer Trading", DefaultValue = true)]
        public bool EnableTrading { get; set; }

        [Parameter("Max Positions", DefaultValue = 1, MinValue = 1)]
        public int MaxPositions { get; set; }

        #endregion

        #region Variables privées

        private string BotLabel = "BystraBot";

        // Asian Session Analysis
        private enum AsianSessionDirection
        {
            Up,
            Down,
            Flat
        }

        private AsianSessionDirection lastAsianSession = AsianSessionDirection.Flat;
        private DateTime lastAsianAnalysisDate = DateTime.MinValue;

        // Order Block Confirmation Tracking
        private OrderBlock pendingOrderBlock = null;
        private bool waitingForOppositeCandle = false;
        private DateTime lastCandleTime = DateTime.MinValue;

        // Order Block Structure
        public class OrderBlock
        {
            public DateTime CreatedTime { get; set; }
            public double TopPrice { get; set; }
            public double BottomPrice { get; set; }
            public bool IsBullish { get; set; }
            public bool IsActive { get; set; }
            public bool HasBeenTested { get; set; }        // A été testé par le prix
            public bool HasBeenRejected { get; set; }      // Le prix a été rejeté par l'OB
            public DateTime LastTestTime { get; set; }     // Quand il a été testé
            public bool IsConfirmed { get; set; }          // OB confirmé (peut être tradé)
            
            // NOUVELLE SAUCE ULTIME: Prix de la bougie initiale A pour vérifier la cassure
            public double InitialCandleHigh { get; set; }  // Plus haut de la bougie A (engulfing initial)
            public double InitialCandleLow { get; set; }   // Plus bas de la bougie A (engulfing initial)
        }

        // Support/Resistance Zone Structure
        public class SupportResistanceZone
        {
            public DateTime CreatedTime { get; set; }
            public double TopPrice { get; set; }
            public double BottomPrice { get; set; }
            public bool IsSupport { get; set; }  // true = support, false = resistance
            public bool IsBroken { get; set; }   // true if zone has been broken
            public DateTime BrokenTime { get; set; }
            public int TouchCount { get; set; }   // number of times price touched this zone
            public double Strength { get; set; }  // zone strength based on touches and time
        }

        private List<OrderBlock> orderBlocks = new List<OrderBlock>();
        private const int MaxOrderBlocks = 50;

        private List<SupportResistanceZone> supportResistanceZones = new List<SupportResistanceZone>();
        private const int MaxSupportResistanceZones = 20;

        // Trading States
        private DateTime lastTradeTime = DateTime.MinValue;
        private DateTime lastCheckedBarTime = DateTime.MinValue;

        // Daily P&L Tracking
        private double dailyProfit = 0;
        private DateTime currentTradingDay = DateTime.MinValue;
        private bool dailyTargetReached = false;
        private bool dailyLossLimitHit = false;

        #endregion

        #region Initialisation

        protected override void OnStart()
        {
            Print("🚀 BystraBot ORDER BLOCKS - Version SAUCE ULTIME !");
            Print($"📊 Stratégie: OB → Bougie opposée → OB confirmation → CASSURE A → TRADE");
            Print($"💰 SL: {(UseDynamicSL ? "Dynamique (mèche)" : StopLossPips + " pips")} | TP: {TakeProfitPips} pips");
            Print($"🔍 Filtre: Max SL {MaxSLDistance} pips");
            Print($"📊 Limites journalières: Target +${DailyProfitTarget} | Limite -${DailyLossLimit}");
            Print($"🎯 Logique RUGA: Détection engulfing simplifiée");

            if (SymbolName.Contains("XAU") || SymbolName.Contains("GOLD") || SymbolName.Contains("GC"))
            {
                Print("✅ Symbole Or détecté - Bot adapté pour ce marché");
            }
            else
            {
                Print("⚠️ Ce bot est optimisé pour XAUUSD !");
            }
        }

        #endregion

        #region Gestion des événements

        protected override void OnTick()
        {
            if (!EnableTrading)
                return;

            // Vérifier les limites journalières
            CheckDailyLimits();

            // Si limites atteintes, pas de trading
            if (dailyTargetReached || dailyLossLimitHit)
                return;

            var currentTime = Server.Time.TimeOfDay;

            // Analyser la session asiatique avant le trading de Londres
            if (currentTime >= TimeSpan.FromHours(7) && currentTime <= TimeSpan.FromHours(8) &&
                lastAsianAnalysisDate.Date != Server.Time.Date)
            {
                AnalyzeAsianSession();
            }

            // Fenêtre de trading Londres: 8h01 - 15h00
            if (currentTime >= TimeSpan.FromHours(8).Add(TimeSpan.FromMinutes(1)) && currentTime <= TimeSpan.FromHours(15))
            {
                // Détection simple Order Blocks et trade immédiat
                DetectAndTradeOrderBlocks();
            }

            // Reset quotidien
            if (currentTime >= TimeSpan.FromHours(0) && currentTime <= TimeSpan.FromMinutes(1))
            {
                ResetDaily();
            }
        }

        protected override void OnPositionOpened(Position position)
        {
            if (position.Label == BotLabel)
            {
                Print($"✅ Position ouverte: {position.TradeType} | Volume: {position.VolumeInUnits} | Prix: {position.EntryPrice}");
            }
        }

        protected override void OnPositionClosed(Position position)
        {
            if (position.Label == BotLabel)
            {
                var profit = position.NetProfit;
                var emoji = profit > 0 ? "💰" : "❌";

                // Mettre à jour le P&L journalier
                UpdateDailyProfit(profit);

                Print($"{emoji} Position fermée: {position.TradeType} | P&L: {profit:F2} {Account.Asset.Name}");
                Print($"📊 P&L journalier: {dailyProfit:F2} {Account.Asset.Name} | Target: {DailyProfitTarget} | Limite: -{DailyLossLimit}");
            }
        }

        protected override void OnStop()
        {
            Print("🛑 BystraBot arrêté");
        }

        #endregion

        #region Fonctions utilitaires

        private int GetOpenPositionsCount()
        {
            int count = 0;
            foreach (var position in Positions)
            {
                if (position.Label == BotLabel && position.SymbolName == SymbolName)
                    count++;
            }
            return count;
        }

        private bool CanOpenNewPosition()
        {
            return GetOpenPositionsCount() < MaxPositions;
        }

        private long GetVolumeInUnits()
        {
            return (long)Symbol.QuantityToVolumeInUnits(Volume);
        }

        #endregion

        #region Order Blocks Simple

        private void DetectAndTradeOrderBlocks()
        {
            if (!CanOpenNewPosition()) return;
            if (Bars.Count < 3) return;

            // Vérifier qu'on n'a pas déjà analysé cette bougie
            var lastCompletedBarTime = Bars.OpenTimes[Bars.Count - 2];
            if (lastCheckedBarTime >= lastCompletedBarTime) return;

            // Utiliser les 2 dernières bougies FERMÉES
            var currentIndex = Bars.Count - 2;  // Bougie fermée actuelle
            var previousIndex = currentIndex - 1;  // Bougie précédente fermée

            // Prix des bougies FERMÉES
            var prevOpen = Bars.OpenPrices[previousIndex];
            var prevClose = Bars.ClosePrices[previousIndex];
            var prevHigh = Bars.HighPrices[previousIndex];
            var prevLow = Bars.LowPrices[previousIndex];
            var currentOpen = Bars.OpenPrices[currentIndex];
            var currentClose = Bars.ClosePrices[currentIndex];
            var currentHigh = Bars.HighPrices[currentIndex];
            var currentLow = Bars.LowPrices[currentIndex];

            // Analyser la tendance une seule fois
            var currentTrend = GetCurrentTrend();

            // Détection Order Block (Engulfing STRICT avec ratio de taille)
            double prevRange = Math.Abs(prevOpen - prevClose);
            double currentRange = Math.Abs(currentOpen - currentClose);

            // La bougie englouttante doit être au moins 1.5x plus grande que l'englouttie
            double minEngulfingRatio = 1.5;
            bool sizeRatioValid = (currentRange >= prevRange * minEngulfingRatio);

            // Bullish OB: Bougie rouge COMPLÈTEMENT englouée par bougie verte PLUS GRANDE
            bool isBullishOB = (prevOpen > prevClose) &&                           // Bougie précédente rouge
                              (currentOpen < currentClose) &&                      // Bougie actuelle verte
                              (currentClose > prevOpen) &&                         // Fermeture > ouverture rouge
                              (currentOpen < prevClose) &&                         // Ouverture < fermeture rouge
                              sizeRatioValid;                                       // Ratio de taille respecté

            // Bearish OB: Bougie verte COMPLÈTEMENT englouée par bougie rouge PLUS GRANDE
            bool isBearishOB = (prevOpen < prevClose) &&                           // Bougie précédente verte
                              (currentOpen > currentClose) &&                      // Bougie actuelle rouge
                              (currentClose < prevOpen) &&                         // Fermeture < ouverture verte
                              (currentOpen > prevClose) &&                         // Ouverture > fermeture verte
                              sizeRatioValid;                                       // Ratio de taille respecté

            if (pendingOrderBlock == null)
            {
                // ÉTAPE 1: Détecter le premier Order Block
                if (isBullishOB)
                {
                    pendingOrderBlock = new OrderBlock
                    {
                        CreatedTime = lastCompletedBarTime,
                        IsBullish = true,
                        TopPrice = Math.Max(prevOpen, currentClose),
                        BottomPrice = Math.Min(prevOpen, currentClose),
                        // SAUCE ULTIME: Stocker les prix de la bougie A (engulfing initial)
                        InitialCandleHigh = Math.Max(prevHigh, currentHigh),  // Plus haut entre les 2 bougies
                        InitialCandleLow = Math.Min(prevLow, currentLow)      // Plus bas entre les 2 bougies
                    };
                    waitingForOppositeCandle = true;
                    Print($"📋 OB HAUSSIER ÉTAPE 1/4 - PROCHAINE bougie DOIT être rouge");
                    Print($"🔍 Prix de référence A: High={pendingOrderBlock.InitialCandleHigh:F2} Low={pendingOrderBlock.InitialCandleLow:F2}");
                }
                else if (isBearishOB)
                {
                    pendingOrderBlock = new OrderBlock
                    {
                        CreatedTime = lastCompletedBarTime,
                        IsBullish = false,
                        TopPrice = Math.Max(prevOpen, currentClose),
                        BottomPrice = Math.Min(prevOpen, currentClose),
                        // SAUCE ULTIME: Stocker les prix de la bougie A (engulfing initial)
                        InitialCandleHigh = Math.Max(prevHigh, currentHigh),  // Plus haut entre les 2 bougies
                        InitialCandleLow = Math.Min(prevLow, currentLow)      // Plus bas entre les 2 bougies
                    };
                    waitingForOppositeCandle = true;
                    Print($"📋 OB BAISSIER ÉTAPE 1/4 - PROCHAINE bougie DOIT être verte");
                    Print($"🔍 Prix de référence A: High={pendingOrderBlock.InitialCandleHigh:F2} Low={pendingOrderBlock.InitialCandleLow:F2}");
                }
            }
            else if (waitingForOppositeCandle)
            {
                // ÉTAPE 2: La PROCHAINE bougie DOIT être opposée - sinon RESET
                bool isOppositeCandle = false;

                if (pendingOrderBlock.IsBullish)
                {
                    // OB haussier: la prochaine DOIT être rouge
                    isOppositeCandle = (currentOpen > currentClose);
                }
                else
                {
                    // OB baissier: la prochaine DOIT être verte
                    isOppositeCandle = (currentOpen < currentClose);
                }

                if (isOppositeCandle)
                {
                    // CONTRÔLE CRITIQUE: La bougie opposée ne doit PAS engloutir l'Order Block initial
                    bool oppositeEngulfsOB = false;

                    if (pendingOrderBlock.IsBullish)
                    {
                        // OB était haussier, bougie rouge ne doit pas l'engloutir complètement
                        // Rouge engloutit si: ouvre > top OB ET ferme < bottom OB
                        oppositeEngulfsOB = (currentOpen > pendingOrderBlock.TopPrice) &&
                                          (currentClose < pendingOrderBlock.BottomPrice);
                    }
                    else
                    {
                        // OB était baissier, bougie verte ne doit pas l'engloutir complètement
                        // Verte engloutit si: ouvre < bottom OB ET ferme > top OB
                        oppositeEngulfsOB = (currentOpen < pendingOrderBlock.BottomPrice) &&
                                          (currentClose > pendingOrderBlock.TopPrice);
                    }

                    if (oppositeEngulfsOB)
                    {
                        Print($"🔄 RESET: Bougie opposée engloutit l'Order Block initial - OB annulé!");
                        ResetOrderBlockState();
                    }
                    else
                    {
                        waitingForOppositeCandle = false;
                        Print($"✅ OB ÉTAPE 2/4 - Bougie opposée OK - PROCHAINE bougie DOIT confirmer OB");
                    }
                }
                else
                {
                    // Pas la bonne bougie opposée = RESET IMMÉDIAT
                    Print($"🔄 RESET: Bougie suivante pas opposée - Séquence cassée");
                    ResetOrderBlockState();
                }
            }
            else
            {
                // ÉTAPE 3: La PROCHAINE bougie DOIT être un VRAI ENGULFING de confirmation
                bool isConfirmingOB = false;
                TradeType tradeDirection = TradeType.Buy;

                if (pendingOrderBlock.IsBullish && isBullishOB)
                {
                    // OB haussier → bougie rouge → ENGULFING haussier VALIDE = LONG
                    isConfirmingOB = true;
                    tradeDirection = TradeType.Buy;
                    Print($"🔍 CONFIRMATION LONG: Prev({prevOpen:F1}-{prevClose:F1}) Current({currentOpen:F1}-{currentClose:F1})");
                    Print($"🔍 Critères: Rouge={prevOpen > prevClose} Verte={currentOpen < currentClose} Close>Open={currentClose > prevOpen} Open<Close={currentOpen < prevClose}");
                    Print($"🔍 Tailles: PrevRange={prevRange:F1}pips CurrentRange={currentRange:F1}pips Ratio={currentRange/prevRange:F1} MinRatio={minEngulfingRatio}");
                }
                else if (!pendingOrderBlock.IsBullish && isBearishOB)
                {
                    // OB baissier → bougie verte → ENGULFING baissier VALIDE = SHORT
                    isConfirmingOB = true;
                    tradeDirection = TradeType.Sell;
                    Print($"🔍 CONFIRMATION SHORT: Prev({prevOpen:F1}-{prevClose:F1}) Current({currentOpen:F1}-{currentClose:F1})");
                    Print($"🔍 Critères: Verte={prevOpen < prevClose} Rouge={currentOpen > currentClose} Close<Open={currentClose < prevOpen} Open>Close={currentOpen > prevClose}");
                    Print($"🔍 Tailles: PrevRange={prevRange:F1}pips CurrentRange={currentRange:F1}pips Ratio={currentRange/prevRange:F1} MinRatio={minEngulfingRatio}");
                }

                if (isConfirmingOB)
                {
                    // 🚀 SAUCE ULTIME - ÉTAPE 4: Vérifier que l'engulfing B casse le plus haut/bas de la bougie A
                    bool breakoutConfirmed = false;
                    
                    if (pendingOrderBlock.IsBullish)
                    {
                        // LONG: L'engulfing B doit casser le PLUS HAUT de la bougie A
                        breakoutConfirmed = (currentHigh > pendingOrderBlock.InitialCandleHigh);
                        Print($"🔍 ÉTAPE 4/4 - Vérification cassure LONG:");
                        Print($"🔍 High bougie B: {currentHigh:F2} vs High bougie A: {pendingOrderBlock.InitialCandleHigh:F2}");
                        Print($"🔍 Cassure confirmée: {breakoutConfirmed} (B doit être > A)");
                    }
                    else
                    {
                        // SHORT: L'engulfing B doit casser le PLUS BAS de la bougie A
                        breakoutConfirmed = (currentLow < pendingOrderBlock.InitialCandleLow);
                        Print($"🔍 ÉTAPE 4/4 - Vérification cassure SHORT:");
                        Print($"🔍 Low bougie B: {currentLow:F2} vs Low bougie A: {pendingOrderBlock.InitialCandleLow:F2}");
                        Print($"🔍 Cassure confirmée: {breakoutConfirmed} (B doit être < A)");
                    }

                    if (!breakoutConfirmed)
                    {
                        Print($"❌ ÉTAPE 4/4 ÉCHOUÉE - Pas de cassure de la bougie A - OB annulé!");
                        ResetOrderBlockState();
                        lastCheckedBarTime = lastCompletedBarTime;
                        return;
                    }

                    // Vérifications des filtres (seulement si cassure confirmée)
                    if (!ShouldTradeWithAsianBias(tradeDirection))
                    {
                        Print($"❌ {tradeDirection} REJETÉ - Contre biais asiatique! Session: {GetAsianDescription(lastAsianSession)}");
                        ResetOrderBlockState();
                        lastCheckedBarTime = lastCompletedBarTime;
                        return;
                    }

                    if (!ShouldTradeWithTrend(tradeDirection))
                    {
                        Print($"❌ {tradeDirection} REJETÉ - Contre-tendance! Tendance: {GetTrendDescription(currentTrend)}");
                        ResetOrderBlockState();
                        lastCheckedBarTime = lastCompletedBarTime;
                        return;
                    }

                    Print($"🎯 OB ÉTAPE 4/4 CONFIRMÉ! SAUCE ULTIME ACTIVÉE! {(tradeDirection == TradeType.Buy ? "LONG" : "SHORT")} EXÉCUTÉ!");

                    // SL correct: Basé sur la bougie de CONFIRMATION (2ème engulfing)
                    double slPrice = tradeDirection == TradeType.Buy ?
                        Bars.LowPrices[currentIndex] :     // LONG: SL sous le low de la bougie verte de confirmation
                        Bars.HighPrices[currentIndex];     // SHORT: SL au-dessus du high de la bougie rouge de confirmation

                    ExecuteSimpleTrade(tradeDirection, slPrice);
                    ResetOrderBlockState();
                }
                else
                {
                    // Pas d'OB de confirmation = RESET IMMÉDIAT
                    Print($"🔄 RESET: Bougie suivante ne confirme pas l'OB - Séquence cassée");
                    ResetOrderBlockState();
                }
            }

            lastCheckedBarTime = lastCompletedBarTime;
        }

        #region Support/Resistance Zone Analysis

        private void UpdateSupportResistanceZones()
        {
            // Identifier les zones de support/résistance basées sur les pivots
            IdentifySupporResistanceZones();

            // Vérifier les cassures de zones existantes
            CheckForZoneBreaks();

            // Nettoyer les zones anciennes
            CleanOldZones();
        }

        private void IdentifySupporResistanceZones()
        {
            if (Bars.Count < 50 + 10) return;

            // Analyser les dernières barres pour identifier les zones
            for (int i = Bars.Count - 50; i < Bars.Count - 3; i++)
            {
                if (IsPivotHigh(i))
                {
                    // Zone de résistance potentielle
                    CreateResistanceZone(i);
                }
                else if (IsPivotLow(i))
                {
                    // Zone de support potentielle
                    CreateSupportZone(i);
                }
            }
        }

        private bool IsPivotHigh(int index)
        {
            if (index < 2 || index >= Bars.Count - 2) return false;

            var currentHigh = Bars.HighPrices[index];

            // Vérifier si c'est un pivot high (plus haut que les 2 bougies de chaque côté)
            return currentHigh > Bars.HighPrices[index - 1] &&
                   currentHigh > Bars.HighPrices[index - 2] &&
                   currentHigh > Bars.HighPrices[index + 1] &&
                   currentHigh > Bars.HighPrices[index + 2];
        }

        private bool IsPivotLow(int index)
        {
            if (index < 2 || index >= Bars.Count - 2) return false;

            var currentLow = Bars.LowPrices[index];

            // Vérifier si c'est un pivot low (plus bas que les 2 bougies de chaque côté)
            return currentLow < Bars.LowPrices[index - 1] &&
                   currentLow < Bars.LowPrices[index - 2] &&
                   currentLow < Bars.LowPrices[index + 1] &&
                   currentLow < Bars.LowPrices[index + 2];
        }

        private void CreateResistanceZone(int pivotIndex)
        {
            var pivotHigh = Bars.HighPrices[pivotIndex];
            var pivotTime = Bars.OpenTimes[pivotIndex];
            var tolerance = 3 * Symbol.PipSize;

            // Vérifier si une zone similaire existe déjà
            var existingZone = supportResistanceZones.FirstOrDefault(z =>
                !z.IsSupport && !z.IsBroken &&
                Math.Abs(z.TopPrice - pivotHigh) <= tolerance * 2);

            if (existingZone != null)
            {
                // Renforcer la zone existante
                existingZone.TouchCount++;
                existingZone.Strength += 1.0;
            }
            else
            {
                // Créer une nouvelle zone de résistance
                var newZone = new SupportResistanceZone
                {
                    CreatedTime = pivotTime,
                    TopPrice = pivotHigh + tolerance,
                    BottomPrice = pivotHigh - tolerance,
                    IsSupport = false,
                    IsBroken = false,
                    TouchCount = 1,
                    Strength = 1.0
                };

                supportResistanceZones.Add(newZone);
            }
        }

        private void CreateSupportZone(int pivotIndex)
        {
            var pivotLow = Bars.LowPrices[pivotIndex];
            var pivotTime = Bars.OpenTimes[pivotIndex];
            var tolerance = 3 * Symbol.PipSize;

            // Vérifier si une zone similaire existe déjà
            var existingZone = supportResistanceZones.FirstOrDefault(z =>
                z.IsSupport && !z.IsBroken &&
                Math.Abs(z.BottomPrice - pivotLow) <= tolerance * 2);

            if (existingZone != null)
            {
                // Renforcer la zone existante
                existingZone.TouchCount++;
                existingZone.Strength += 1.0;
            }
            else
            {
                // Créer une nouvelle zone de support
                var newZone = new SupportResistanceZone
                {
                    CreatedTime = pivotTime,
                    TopPrice = pivotLow + tolerance,
                    BottomPrice = pivotLow - tolerance,
                    IsSupport = true,
                    IsBroken = false,
                    TouchCount = 1,
                    Strength = 1.0
                };

                supportResistanceZones.Add(newZone);
            }
        }

        private void CheckForZoneBreaks()
        {
            foreach (var zone in supportResistanceZones.Where(z => !z.IsBroken).ToList())
            {
                // Vérifier les dernières bougies pour des cassures
                for (int i = Math.Max(0, Bars.Count - 10); i < Bars.Count; i++)
                {
                    var barHigh = Bars.HighPrices[i];
                    var barLow = Bars.LowPrices[i];
                    var barClose = Bars.ClosePrices[i];
                    var barTime = Bars.OpenTimes[i];

                    if (zone.IsSupport)
                    {
                        // Vérifier cassure de support (clôture en dessous)
                        if (barClose < zone.BottomPrice && barLow < zone.BottomPrice)
                        {
                            zone.IsBroken = true;
                            zone.BrokenTime = barTime;
                            Print($"🔻 SUPPORT CASSÉ à {zone.BottomPrice:F2} - Pas de LONG autorisé!");
                        }
                    }
                    else
                    {
                        // Vérifier cassure de résistance (clôture au-dessus)
                        if (barClose > zone.TopPrice && barHigh > zone.TopPrice)
                        {
                            zone.IsBroken = true;
                            zone.BrokenTime = barTime;
                            Print($"🔺 RÉSISTANCE CASSÉE à {zone.TopPrice:F2} - Pas de SHORT autorisé!");
                        }
                    }
                }
            }
        }

        private void CleanOldZones()
        {
            var cutoffTime = Server.Time.AddDays(-7); // Garder zones des 7 derniers jours

            supportResistanceZones.RemoveAll(z => z.CreatedTime < cutoffTime);

            // Limiter le nombre de zones
            if (supportResistanceZones.Count > MaxSupportResistanceZones)
            {
                supportResistanceZones = supportResistanceZones
                    .OrderByDescending(z => z.Strength)
                    .Take(MaxSupportResistanceZones)
                    .ToList();
            }
        }

        private bool IsNearBrokenSupport(double price)
        {
            var tolerance = 3 * Symbol.PipSize;

            return supportResistanceZones.Any(zone =>
                zone.IsSupport && zone.IsBroken &&
                price >= (zone.BottomPrice - tolerance) &&
                price <= (zone.TopPrice + tolerance));
        }

        private bool IsNearBrokenResistance(double price)
        {
            var tolerance = 3 * Symbol.PipSize;

            return supportResistanceZones.Any(zone =>
                !zone.IsSupport && zone.IsBroken &&
                price >= (zone.BottomPrice - tolerance) &&
                price <= (zone.TopPrice + tolerance));
        }

        #endregion

        #region Trend Analysis

        private enum TrendDirection
        {
            Bullish,
            Bearish,
            Sideways
        }

        private TrendDirection GetCurrentTrend()
        {
            if (!EnableTrendFilter) return TrendDirection.Sideways;
            if (Bars.Count < TrendAnalysisBars + 5) return TrendDirection.Sideways;

            // Analyser les TrendAnalysisBars dernières bougies
            var startIndex = Bars.Count - TrendAnalysisBars - 1;
            var endIndex = Bars.Count - 2; // Dernière bougie fermée

            var startPrice = Bars.ClosePrices[startIndex];
            var endPrice = Bars.ClosePrices[endIndex];

            // Calculer la pente générale
            var priceChange = endPrice - startPrice;
            var priceChangePercent = (priceChange / startPrice) * 100;

            // Analyser les points hauts et bas récents pour confirmer la tendance
            var recentHighs = GetRecentHighs(TrendAnalysisBars / 2);
            var recentLows = GetRecentLows(TrendAnalysisBars / 2);

            bool isUptrend = IsUptrend(recentHighs, recentLows, priceChangePercent);
            bool isDowntrend = IsDowntrend(recentHighs, recentLows, priceChangePercent);

            if (isUptrend) return TrendDirection.Bullish;
            if (isDowntrend) return TrendDirection.Bearish;
            return TrendDirection.Sideways;
        }

        private List<double> GetRecentHighs(int barsCount)
        {
            var highs = new List<double>();
            var endIndex = Bars.Count - 2;
            var startIndex = Math.Max(0, endIndex - barsCount);

            for (int i = startIndex + 2; i <= endIndex - 2; i++)
            {
                if (IsPivotHigh(i))
                {
                    highs.Add(Bars.HighPrices[i]);
                }
            }

            return highs.OrderBy(x => x).ToList(); // Trier par prix croissant
        }

        private List<double> GetRecentLows(int barsCount)
        {
            var lows = new List<double>();
            var endIndex = Bars.Count - 2;
            var startIndex = Math.Max(0, endIndex - barsCount);

            for (int i = startIndex + 2; i <= endIndex - 2; i++)
            {
                if (IsPivotLow(i))
                {
                    lows.Add(Bars.LowPrices[i]);
                }
            }

            return lows.OrderBy(x => x).ToList(); // Trier par prix croissant
        }

        private bool IsUptrend(List<double> recentHighs, List<double> recentLows, double priceChangePercent)
        {
            // Condition 1: Prix général en hausse
            if (priceChangePercent <= 0.05) return false; // Au moins 0.05% de hausse

            // Condition 2: Highs et lows ascendants (si on en a assez)
            if (recentHighs.Count >= 2)
            {
                var lastHigh = recentHighs.Last();
                var previousHigh = recentHighs[recentHighs.Count - 2];
                if (lastHigh <= previousHigh) return false; // Highs doivent être ascendants
            }

            if (recentLows.Count >= 2)
            {
                var lastLow = recentLows.Last();
                var previousLow = recentLows[recentLows.Count - 2];
                if (lastLow <= previousLow) return false; // Lows doivent être ascendants
            }

            return true;
        }

        private bool IsDowntrend(List<double> recentHighs, List<double> recentLows, double priceChangePercent)
        {
            // Condition 1: Prix général en baisse
            if (priceChangePercent >= -0.05) return false; // Au moins 0.05% de baisse

            // Condition 2: Highs et lows descendants (si on en a assez)
            if (recentHighs.Count >= 2)
            {
                var lastHigh = recentHighs.Last();
                var previousHigh = recentHighs[recentHighs.Count - 2];
                if (lastHigh >= previousHigh) return false; // Highs doivent être descendants
            }

            if (recentLows.Count >= 2)
            {
                var lastLow = recentLows.Last();
                var previousLow = recentLows[recentLows.Count - 2];
                if (lastLow >= previousLow) return false; // Lows doivent être descendants
            }

            return true;
        }

        private bool ShouldTradeWithTrend(TradeType tradeType)
        {
            if (!EnableTrendFilter) return true;

            var currentTrend = GetCurrentTrend();

            switch (currentTrend)
            {
                case TrendDirection.Bullish:
                    // En tendance haussière: privilégier les LONG, éviter les SHORT en mid-trend
                    return tradeType == TradeType.Buy;

                case TrendDirection.Bearish:
                    // En tendance baissière: privilégier les SHORT, éviter les LONG en mid-trend
                    return tradeType == TradeType.Sell;

                case TrendDirection.Sideways:
                    // En range: accepter les deux directions
                    return true;

                default:
                    return true;
            }
        }

        private string GetTrendDescription(TrendDirection trend)
        {
            switch (trend)
            {
                case TrendDirection.Bullish: return "🔺 HAUSSIÈRE";
                case TrendDirection.Bearish: return "🔻 BAISSIÈRE";
                case TrendDirection.Sideways: return "↔️ RANGE";
                default: return "❓ INDÉTERMINÉE";
            }
        }

        #endregion

        #region Asian Session Analysis

        private void AnalyzeAsianSession()
        {
            if (!EnableAsianSessionFilter) return;
            if (Bars.Count < 50) return;

            // Fenêtre session asiatique: 00h00 - 07h00 UTC
            var asianStartTime = Server.Time.Date; // 00h00 aujourd'hui
            var asianEndTime = asianStartTime.AddHours(7); // 07h00 aujourd'hui

            // Trouver les indices des barres correspondantes
            int startIndex = -1, endIndex = -1;

            for (int i = Bars.Count - 1; i >= 0; i--)
            {
                var barTime = Bars.OpenTimes[i];

                if (endIndex == -1 && barTime <= asianEndTime)
                {
                    endIndex = i;
                }

                if (barTime >= asianStartTime)
                {
                    startIndex = i;
                }

                // Arrêter si on a trouvé la fenêtre complète
                if (startIndex != -1 && endIndex != -1)
                    break;

                // Éviter de chercher trop loin dans le passé
                if (barTime < asianStartTime.AddDays(-1))
                    break;
            }

            if (startIndex == -1 || endIndex == -1 || startIndex >= endIndex)
            {
                Print("⚠️ Impossible d'analyser la session asiatique - données insuffisantes");
                return;
            }

            // Prix de début et fin de session asiatique
            var asianOpenPrice = Bars.OpenPrices[startIndex];
            var asianClosePrice = Bars.ClosePrices[endIndex];
            var asianHigh = Bars.HighPrices.Skip(startIndex).Take(endIndex - startIndex + 1).Max();
            var asianLow = Bars.LowPrices.Skip(startIndex).Take(endIndex - startIndex + 1).Min();

            // Calculer la direction de la session
            var asianMove = asianClosePrice - asianOpenPrice;
            var asianMovePips = Math.Abs(asianMove / Symbol.PipSize);
            var asianRangePips = (asianHigh - asianLow) / Symbol.PipSize;

            // Déterminer la direction avec un seuil minimum
            const double minMovePips = 10; // Mouvement minimum pour être considéré

            if (asianMove > 0 && asianMovePips >= minMovePips)
            {
                lastAsianSession = AsianSessionDirection.Up;
            }
            else if (asianMove < 0 && asianMovePips >= minMovePips)
            {
                lastAsianSession = AsianSessionDirection.Down;
            }
            else
            {
                lastAsianSession = AsianSessionDirection.Flat;
            }

            lastAsianAnalysisDate = Server.Time.Date;

            // Log de l'analyse
            Print($"🌅 ANALYSE SESSION ASIATIQUE (00h-07h UTC):");
            Print($"📊 Ouverture: {asianOpenPrice:F2} → Clôture: {asianClosePrice:F2}");
            Print($"📏 Mouvement: {asianMove:F1} pips | Range: {asianRangePips:F1} pips");
            Print($"🎯 Direction: {GetAsianDescription(lastAsianSession)}");
            Print($"💡 Biais Londres: Privilégier les {(lastAsianSession == AsianSessionDirection.Up ? "SHORT (retracement)" : lastAsianSession == AsianSessionDirection.Down ? "LONG (retracement)" : "BOTH")}");
        }

        private bool ShouldTradeWithAsianBias(TradeType tradeType)
        {
            if (!EnableAsianSessionFilter) return true;

            switch (lastAsianSession)
            {
                case AsianSessionDirection.Up:
                    // Session asiatique haussière: Londres fait un retracement (SHORT)
                    return tradeType == TradeType.Sell;

                case AsianSessionDirection.Down:
                    // Session asiatique baissière: Londres fait un retracement (LONG)
                    return tradeType == TradeType.Buy;

                case AsianSessionDirection.Flat:
                    // Session plate: accepter les deux directions
                    return true;

                default:
                    return true;
            }
        }

        private string GetAsianDescription(AsianSessionDirection direction)
        {
            switch (direction)
            {
                case AsianSessionDirection.Up: return "🔺 HAUSSIÈRE";
                case AsianSessionDirection.Down: return "🔻 BAISSIÈRE";
                case AsianSessionDirection.Flat: return "↔️ PLATE";
                default: return "❓ INDÉTERMINÉE";
            }
        }

        #endregion

        #region Order Block Confirmation System

        private void ResetOrderBlockState()
        {
            pendingOrderBlock = null;
            waitingForOppositeCandle = false;
        }

        #endregion

        private void ExecuteSimpleTrade(TradeType tradeType, double wickPrice = 0)
        {
            var volumeInUnits = GetVolumeInUnits();
            var currentPrice = tradeType == TradeType.Sell ? Symbol.Bid : Symbol.Ask;

            int stopLossPips;
            string slDescription;

            if (UseDynamicSL && wickPrice > 0)
            {
                // SL dynamique basé sur la mèche de la bougie engloutie + 20 pips de sécurité
                double slDistance = Math.Abs(currentPrice - wickPrice);
                stopLossPips = (int)Math.Round(slDistance / Symbol.PipSize) + 20;

                // Filtre: rejeter si SL trop grand
                if (stopLossPips > MaxSLDistance)
                {
                    Print($"❌ Order Block rejeté: SL trop grand ({stopLossPips} pips > {MaxSLDistance} pips max)");
                    Print($"🔍 Entry: {currentPrice:F2} | Mèche: {wickPrice:F2} | Distance: {stopLossPips} pips");
                    return;
                }

                // Sécurité: minimum 70 pips (50+20)
                stopLossPips = Math.Max(70, stopLossPips);
                slDescription = $"{stopLossPips} pips (mèche @ {wickPrice:F2} + 20 pips)";
            }
            else
            {
                // SL fixe (paramètre) - vérifier aussi le filtre
                stopLossPips = StopLossPips;
                if (stopLossPips > MaxSLDistance)
                {
                    Print($"❌ Order Block rejeté: SL fixe trop grand ({stopLossPips} pips > {MaxSLDistance} pips max)");
                    return;
                }
                slDescription = $"{stopLossPips} pips (fixe)";
            }

            int takeProfitPips = TakeProfitPips;

            // Utilisation de la méthode PIPS qui fonctionnait
            var result = ExecuteMarketOrder(tradeType, SymbolName, volumeInUnits, BotLabel, stopLossPips, takeProfitPips);

            if (result.IsSuccessful)
            {
                Print($"🚀 ORDER BLOCK TRADE: {tradeType} | Prix: {currentPrice:F2}");
                Print($"🛑 SL: {slDescription}");
                Print($"🎯 TP: {takeProfitPips} pips");
            }
            else
            {
                Print($"❌ Erreur Order Block Trade: {result.Error}");
            }
        }

        private void CheckDailyLimits()
        {
            var today = Server.Time.Date;

            // Nouveau jour de trading
            if (currentTradingDay != today)
            {
                ResetDaily();
                currentTradingDay = today;
            }
        }

        private void UpdateDailyProfit(double tradeProfit)
        {
            dailyProfit += tradeProfit;

            // Vérifier target de profit
            if (dailyProfit >= DailyProfitTarget && !dailyTargetReached)
            {
                dailyTargetReached = true;
                Print($"🎯 TARGET JOURNALIER ATTEINT! +${dailyProfit:F2} ≥ +${DailyProfitTarget}");
                Print($"✋ Trading arrêté pour aujourd'hui - Objectif accompli!");
            }

            // Vérifier limite de perte
            if (dailyProfit <= -DailyLossLimit && !dailyLossLimitHit)
            {
                dailyLossLimitHit = true;
                Print($"🛑 LIMITE DE PERTE ATTEINTE! -${Math.Abs(dailyProfit):F2} ≥ ${DailyLossLimit}");
                Print($"✋ Trading arrêté pour aujourd'hui - Protection du compte!");
            }
        }

        private void ResetDaily()
        {
            dailyProfit = 0;
            dailyTargetReached = false;
            dailyLossLimitHit = false;
            Print("🔄 Reset quotidien - Nouvelles limites P&L activées");
        }

        #endregion
    }
}
