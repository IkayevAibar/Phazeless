using Phazeless.Combat;
using Phazeless.Duel;

namespace Phazeless.Menu
{
    /// <summary>The names the menu shows, in Russian (the log lines keep the English ones).</summary>
    public static class MenuText
    {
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

        public static string Of(Loadout loadout) => Of(loadout.Weapon()) + (loadout.HasShield() ? " и щит" : "");

        public static string Of(Outfit outfit)
        {
            if (outfit.Nothing) return "ничего";
            var body = outfit.Body;
            var head = outfit.Head;
            if (body.HasValue && head.HasValue) return Of(body.Value) + " и " + Of(head.Value);
            return Of(body ?? head.Value);
        }

        public static string Of(DuelFighter fighter)
        {
            switch (fighter)
            {
                case DuelFighter.Ghoul: return "упырь";
                case DuelFighter.Warden: return "Страж склепа (босс)";
                case DuelFighter.Autopilot: return "автопилот (тело игрока)";
                default: return "скелет";
            }
        }

        /// <summary>The network code's reasons (English, they are also log lines) in Russian where known; the rest as they are.</summary>
        public static string NetError(string error)
        {
            if (string.IsNullOrEmpty(error)) return "неизвестная ошибка.";
            (string English, string Russian)[] known =
            {
                ("No answer from ", "нет ответа от "),
                ("Could not host on UDP port ", "не удалось открыть игру на порту UDP "),
                ("Could not start connecting to ", "не удалось начать подключение к "),
                ("The host refused: ", "хост отказал: "),
                ("Disconnected by the host: ", "хост отключил: "),
                ("The host closed the session or the connection was lost.", "хост закрыл игру или связь пропала."),
                ("Different game versions", "разные версии игры"),
            };
            foreach (var (en, ru) in known)
                if (error.StartsWith(en, System.StringComparison.Ordinal))
                {
                    string rest = error.Substring(en.Length);
                    rest = rest.Replace(". Is it already in use?", " — он, видимо, уже занят.").Replace(". Is the address right?", " — верен ли адрес?");
                    return ru + rest;
                }
            return error;
        }

        public static string OnOff(bool on) => on ? "вкл." : "выкл.";
        public static string Percent(float v) => UnityEngine.Mathf.RoundToInt(v * 100f) + "%";
    }
}
