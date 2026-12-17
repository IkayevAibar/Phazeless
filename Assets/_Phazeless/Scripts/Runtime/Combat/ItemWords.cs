namespace Phazeless.Combat
{
    /// <summary>The names of the items as players read them, in Russian (the log lines keep the English ones: <see cref="Weapons"/>' Name()).</summary>
    public static class ItemWords
    {
        /// <summary>"булава", "кольчуга": lower case, as in the middle of a line.</summary>
        public static string Of(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.Sword: return "меч";
                case ItemKind.Mace: return "булава";
                case ItemKind.Dagger: return "кинжал";
                case ItemKind.Spear: return "копьё";
                case ItemKind.Greatsword: return "двуручный меч";
                case ItemKind.Halberd: return "алебарда";
                case ItemKind.Axe: return "топор";
                case ItemKind.Fists: return "кулаки";
                case ItemKind.PaddedCoat: return "стёганка";
                case ItemKind.Mail: return "кольчуга";
                case ItemKind.Breastplate: return "кираса";
                case ItemKind.Helmet: return "шлем";
                case ItemKind.Shield: return "щит";
                default: return kind.Name();
            }
        }

        /// <summary>The genitive: "вместо булавы".</summary>
        public static string Genitive(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.Sword: return "меча";
                case ItemKind.Mace: return "булавы";
                case ItemKind.Dagger: return "кинжала";
                case ItemKind.Spear: return "копья";
                case ItemKind.Greatsword: return "двуручного меча";
                case ItemKind.Halberd: return "алебарды";
                case ItemKind.Axe: return "топора";
                case ItemKind.Fists: return "кулаков";
                case ItemKind.PaddedCoat: return "стёганки";
                case ItemKind.Mail: return "кольчуги";
                case ItemKind.Breastplate: return "кирасы";
                case ItemKind.Helmet: return "шлема";
                case ItemKind.Shield: return "щита";
                default: return kind.Name();
            }
        }

        /// <summary>"Булава": as a title.</summary>
        public static string Title(ItemKind kind)
        {
            string s = Of(kind);
            return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }
    }
}
