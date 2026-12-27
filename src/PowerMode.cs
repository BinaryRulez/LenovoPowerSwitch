using System.Drawing;

namespace LenovoPowerSwitch
{
    /// <summary>Values of the Lenovo firmware (GetSmartFanMode / SetSmartFanMode).</summary>
    internal enum PowerMode
    {
        /// <summary>Of this program only, never sent to the firmware: ECO, while testing what it accepts.</summary>
        EcoTest = -1,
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

        /// <summary>The modes that can have a fan speed and a temperature: the three modes, and "Perso" with its own power limits.</summary>
        public static readonly PowerMode[] Targets = { PowerMode.Eco, PowerMode.Balanced, PowerMode.Performance, PowerMode.Custom };

        /// <summary>Everything the user can choose, in display order.</summary>
        public static readonly PowerMode[] Choices = { PowerMode.Eco, PowerMode.Balanced, PowerMode.Performance, PowerMode.Custom, PowerMode.EcoTest };

        /// <summary>Depends on the fan table of the PC, and on mains power.</summary>
        public static bool IsOwn(this PowerMode mode) => mode == PowerMode.Custom || mode == PowerMode.EcoTest;

        /// <summary>One of the modes, with a fan speed and a temperature chosen by the user.</summary>
        public static string CustomName(this PowerMode mode) => mode == PowerMode.Custom ? mode.Name() : mode.Name() + " sur mesure";

        public static string Name(this PowerMode mode)
        {
            switch (mode)
            {
                case PowerMode.Eco: return "ECO";
                case PowerMode.Balanced: return "Équilibré";
                case PowerMode.Performance: return "Performance";
                case PowerMode.Extreme: return "Extrême";
                case PowerMode.Custom: return "Perso";
                case PowerMode.EcoTest: return "ECO Test";
                default: return "Mode inconnu";
            }
        }

        public static string Description(this PowerMode mode)
        {
            switch (mode)
            {
                case PowerMode.Eco: return "Silencieux, faible consommation";
                case PowerMode.Balanced: return "S'adapte à l'utilisation";
                case PowerMode.Custom: return "Tes propres réglages";
                case PowerMode.EcoTest: return "Garder son ventilateur, changer le reste ?";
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
                case PowerMode.Custom: return System.Drawing.Color.FromArgb(125, 80, 215);
                case PowerMode.EcoTest: return System.Drawing.Color.FromArgb(0, 135, 150);
                default: return System.Drawing.Color.FromArgb(110, 115, 125);
            }
        }
    }
}
