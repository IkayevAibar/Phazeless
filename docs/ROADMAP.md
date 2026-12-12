# Дорожная карта прототипа

1. ✅ **Активный рэгдолл** — физическое тело на ConfigurableJoint, баланс, ходьба, падение и подъём. *(готово; первая версия проверена в Unity, баланс и ходьба переписаны на шаге 2 и ждут проверки игрой)*
2. ✅ **Удары мышью** — меч в правой руке, движение мыши ведёт руку и клинок, урон от скорости клинка и места попадания. *(готово, ждёт проверки игрой в Unity)*
3. **Кооператив 2–4 игрока** — Netcode for GameObjects + Unity Relay, host/join. Хост симулирует физику, клиенты шлют ввод (`PlayerInputFrame`).
4. **Скелет-враг** — тот же `ActiveRagdoll` + простой ИИ вместо `PlayerController`.
5. **Цепочка случайных комнат** — генерация из модулей KayKit Dungeon, переходы между комнатами.

## Ассеты (скачать локально, когда дойдём до них)

- KayKit Dungeon Remastered / Skeletons / Adventurers (CC0) — https://kaylousberg.itch.io
- Quaternius Ultimate packs (CC0) — https://quaternius.com
- Анимации Mixamo (бесплатно, нужен аккаунт Adobe) — https://www.mixamo.com
