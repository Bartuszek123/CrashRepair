namespace CrashRepair
{
    /// <summary>
    /// One option of the "What to repair" group. Each name is also the name of its
    /// toggle in <see cref="Setting"/> and of its locale entry, so an option is
    /// added in three places: here, a Setting property and a LocaleEN line
    /// (Setting.kToggles fails at load when the property is missing).
    /// </summary>
    [System.Flags]
    public enum RepairOption
    {
        None = 0,
        /// <summary>Broken objects and broken roads together: the rebuilds after removing one read the other.</summary>
        BrokenObjects = 1 << 0,
        ZonelessBuildings = 1 << 1,
        PowerLinks = 1 << 2,
        TransitVehicles = 1 << 3,
        StreetTrees = 1 << 4,
        MapRequirements = 1 << 5,
        TransportStatistics = 1 << 6,
        WeatherEffects = 1 << 7,
        CompanyBrands = 1 << 8,
        LevelUps = 1 << 9,
        Policies = 1 << 10,
        ServiceBudgets = 1 << 11,
        Chirps = 1 << 12,
        ModList = 1 << 13
    }

    /// <summary>
    /// What one repair run may change. A run with every option off still scans and
    /// reports everything; <see cref="Scan"/> is the load-time report-only run.
    /// </summary>
    public sealed class RepairOptions
    {
        public RepairOptions(RepairOption enabled) : this(enabled, false)
        {
        }

        private RepairOptions(RepairOption enabled, bool scanOnly, bool force = false)
        {
            m_Enabled = enabled;
            m_ScanOnly = scanOnly;
            isForced = force;
        }

        /// <summary>
        /// The same repairs, also in a city that was opened before every asset was there: the
        /// player was told that loading it again would bring those objects back.
        /// </summary>
        public RepairOptions Forced() => new RepairOptions(m_Enabled, m_ScanOnly, true);

        /// <summary>See <see cref="Forced"/>.</summary>
        public bool isForced { get; }

        /// <summary>Report only (the load-time scan).</summary>
        public static readonly RepairOptions Scan = new RepairOptions(RepairOption.None, true);

        private readonly RepairOption m_Enabled;
        private readonly bool m_ScanOnly;

        /// <summary>
        /// The load-time scan: besides reporting, it runs the steps that are only valid
        /// right after loading (unhandled references, pack states).
        /// </summary>
        public bool isScan => m_ScanOnly;

        public bool Has(RepairOption option) => (m_Enabled & option) == option;

        public override string ToString() => isScan ? "Scan" : $"Repair({m_Enabled}{(isForced ? ", forced" : string.Empty)})";
    }
}
