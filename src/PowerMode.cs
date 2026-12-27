using System.Drawing;

namespace LenovoPowerSwitch
{
    /// <summary>Values of the Lenovo firmware (GetSmartFanMode / SetSmartFanMode).</summary>
    internal enum PowerMode
    {
        Unknown = 0,
        Eco = 1,
        Balanced = 2,
        Performance = 3,
        Extreme = 224,
        Custom = 255,
    }

    internal static class PowerModes
    {
        /// <summary>The modes offered to the user, in display order.</summary>
        public static readonly PowerMode[] All = { PowerMode.Eco, PowerMode.Balanced, PowerMode.Performance };

        /// <summary>One of the three modes, with a fan speed and a temperature chosen by the user.</summary>
        public static string CustomName(this PowerMode mode) => mode.Name() + " sur mesure";

        public static string Name(this PowerMode mode)
        {
            switch (mode)
            {
                case PowerMode.Eco: return "ECO";
                case PowerMode.Balanced: return "Équilibré";
                case PowerMode.Performance: return "Performance";
                case PowerMode.Extreme: return "Extrême";
                case PowerMode.Custom: return "Personnalisé";
                default: return "Mode inconnu";
            }
        }

        public static string Description(this PowerMode mode)
        {
            switch (mode)
            {
                case PowerMode.Eco: return "Silencieux, faible consommation";
                case PowerMode.Balanced: return "S'adapte à l'utilisation";
                default: return "Vitesse maximale, ventilateurs plus rapides";
            }
        }

        public static Color Color(this PowerMode mode)
        {
            switch (mode)
            {
                case PowerMode.Eco: return System.Drawing.Color.FromArgb(22, 150, 70);
                case PowerMode.Balanced: return System.Drawing.Color.FromArgb(240, 125, 0);
                case PowerMode.Performance: case PowerMode.Extreme: return System.Drawing.Color.FromArgb(215, 30, 40);
                default: return System.Drawing.Color.FromArgb(110, 115, 125);
            }
        }
    }
}
