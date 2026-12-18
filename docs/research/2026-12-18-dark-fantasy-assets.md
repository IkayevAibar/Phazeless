# Бесплатные 3D-ассеты для мрачного вида в духе Exanima

Дата: 2026-12-18. Ничего не скачивалось. Только чтение страниц.

Метки проверки:
- **проверено** — лицензию я читал на странице самого ассета или на странице лицензии сайта.
- **API** — Sketchfab отдаёт страницы моделей только через JavaScript. Лицензию, число полигонов и текстур я брал из публичного API Sketchfab (`https://api.sketchfab.com/v3/models/<uid>`). Это те же данные, что на странице модели. Страница модели: `https://sketchfab.com/3d-models/<uid>`.
- **[сниппет]** — страница не открылась, видел только выдержку в поиске. Такие пункты слабее остальных.

Общие оговорки:
- Картинок я не видел. Стиль (реализм или мультяшность) выведен из названий, тегов и описаний. Перед выбором надо посмотреть модель глазами.
- Для Sketchfab API не даёт форматы архива, размер скачивания, разрешение текстур и список костей. Окно скачивания требует входа. У каждой модели Sketchfab есть автоконвертированный glTF/GLB и исходный файл автора.
- OpenGameArt отвечал HTTP 403 на все страницы. Ничего оттуда не проверено.
- Официальный FAQ Mixamo (helpx.adobe.com) отвечал 403. Условия Mixamo ниже — по сниппетам.
- CC-BY значит: в игре и в репозитории нужен файл с авторами. Всё помеченное **CC-BY** требует указания автора.

---

## 0. Как модель ложится на наш рэгдолл

Сейчас `KayKitBody.Map` ищет кости по именам KayKit: `hips`, `spine`, `chest`, `head`, `upperarm.l`, `lowerarm.l`, `wrist.l`, `upperleg.l`, `lowerleg.l`, `foot.l`. Запястье прибито к LowerArm.

Скелет Mixamo (`mixamorig:`) и почти любой Unity Humanoid ложатся так:

| Наша кость | Mixamo |
|---|---|
| Pelvis | Hips |
| Chest | Spine2 (Spine, Spine1 — лишние, не прибивать) |
| Head | Head (Neck лишняя) |
| UpperArmL/R | LeftArm / RightArm (Shoulder — ключица, лишняя) |
| LowerArmL/R | LeftForeArm / RightForeArm |
| запястье у рукояти | LeftHand / RightHand |
| ThighL/R | LeftUpLeg / RightUpLeg |
| ShinL/R | LeftLeg / RightLeg |
| FootL/R | LeftFoot / RightFoot (ToeBase лишняя) |

Лишние: пальцы, ToeBase, Neck, Shoulder, Spine/Spine1. Скручивающих (twist) костей у Mixamo нет. Нужна вторая таблица имён в `Map` или поиск по Unity Humanoid avatar. Это **мой вывод**, кода я не менял.

---

## 1. Воин в средневековых доспехах, реалистичные пропорции

Главное: **не нашёл ни одной бесплатной модели, которая одновременно реалистична, в доспехах, CC0 и с ригом.** CC0 — либо стилизованное, либо без рига. Реалистичные с ригом — только CC-BY на Sketchfab.

- 1.1 **Medieval Knight | Sculpture | Game ready** — Sketchfab, uid `6cdd055b4afa41eb9360dbbfe75c7f10`. https://sketchfab.com/3d-models/6cdd055b4afa41eb9360dbbfe75c7f10
  - Лицензия: **CC-BY 4.0**, нужен автор. API: https://api.sketchfab.com/v3/models/6cdd055b4afa41eb9360dbbfe75c7f10
  - ~41,7k граней, 22k вершин, 17 текстур, 1 анимация. Скульпт в ZBrush.
  - Форматы: glTF/GLB + исходник автора (какой — не указано). Размер: не указано. Разрешение текстур: не указано.
  - Риг: автор пишет, что idle сделан в Mixamo. Значит, скелет скорее всего Mixamo — **мой вывод, не проверено**. Ложится по таблице из раздела 0.
  - Шлем отдельно: не указано.
- 1.2 **Parameswara Chronicles: Portugese Knight Idle** — Sketchfab, uid `c6d8bbbac877415ead6757d3e42208fc`. https://sketchfab.com/3d-models/c6d8bbbac877415ead6757d3e42208fc
  - **CC-BY 4.0** (API). ~14,7k граней, 3 текстуры, 1 анимация.
  - Риг: в описании «rigged in Mixamo» — скелет Mixamo, ложится по разделу 0.
  - Исторический португальский рыцарь. Полигонов мало, детализация, вероятно, скромная. Размер, форматы, шлем: не указано.
- 1.3 **Warrior** — Sketchfab, uid `5faf9bb957834d038756c33a28c6e00d`. https://sketchfab.com/3d-models/5faf9bb957834d038756c33a28c6e00d
  - **CC-BY 4.0** (API). ~68,3k граней, 13 текстур, 3 материала, текстуры 2048 (по описанию), 1 анимация.
  - Раннесредневековый воин: кольчуга, шлем, топор, меч, щит. На бумаге ближе всех к мрачному историческому виду.
  - Риг есть, тип скелета не указан. Размер: не указано. Шлем отдельно: не указано.
- 1.4 **Pale Knight Animated** — Sketchfab, uid `9594a385689745eb89effb9f57d72142`. **CC-BY 4.0** (API). ~59,8k граней, 16 текстур, теги dark-fantasy, gameready. Автор предупреждает, что риг «extremely simple» — свой скелет, кости не проверены.
- 1.5 **Medieval Knight Armor (Low-poly / Rigged)** — Sketchfab, uid `428913948904425e8daec81eea9aa287`. **CC-BY 4.0** (API). ~99k граней, 102 текстуры (тяжело), PBR, тег realistic. Возможно, только доспех без тела — не ясно.
- 1.6 Ещё CC-BY с ригом, стиль не видел (все API): Armored Guard Knight Rig `b7bba7eddb13470b88eb8b24531cb6b3` (25,5k), Black Knight Walking `fb7e7b1792154c51800c21ead60a5a31` (35,7k, 4 анимации, теги gothic/undead), Armored King `e3978fb660cf47278485d44eeba488ef` (17,3k), Knight `5a8eb53bbdee49b3906bf5decadb6c2b` (52,5k).
- 1.7 **Quaternius Universal Base Characters** — https://quaternius.com/packs/universalbasecharacters.html
  - **CC0**, проверено на этой странице.
  - FBX, OBJ, Blend, glTF. ~13k треугольников в среднем. Размер и разрешение текстур: не указано.
  - Гуманоидный риг под ретаргет в любом движке. Mixamo не упоминается. 6 тел, в том числе с «Regular» пропорциями.
  - **Доспехов нет.** Годится как CC0-тело, на которое надо надеть доспех. Бесплатна только часть набора, уровень «Source» платный.
- 1.8 **MakeHuman / MPFB** — https://static.makehumancommunity.org (FAQ и страница лицензии)
  - Экспортированные модели — **CC0**, основные ассеты — CC0. Пользовательские ассеты бывают CC-BY [сниппет].
  - Реалистичные пропорции, свой скелет (есть игровой вариант). **Доспехов и лат для него я не нашёл.**
- 1.9 **Full Plate Medieval Knight** — Sketchfab, uid `b7497603cf89435b953ba5715dd98f4e`. **CC0** (API). ~29,3k треугольников, GLB, 2K PBR, A-поза.
  - **Без рига. Сделана ИИ** (тег ai-generated), подправлена в Blender. Топология под скиннинг — риск.
  - У того же автора много отдельных CC0-частей доспеха (шлем, кираса, наплечники, перчатки), тоже ИИ, без рига. Годятся только как жёсткие насадки на кости.
- 1.10 Отклонено по стилю: Quaternius **LowPoly Animated Knight** (https://quaternius.itch.io/lowpoly-animated-knight, CC0, FBX/OBJ/Blend, ~8 МБ) — лоупольный и стилизованный. OpenGameArt «Knight (Rigged - Mid Poly)» — CC0, Rigify, .blend [сниппет]. itch.io Fullplate Armor Knight — CC0, но PSX-лоуполи [сниппет].

### Mixamo

- Mixamo **не CC0**. Персонажи и анимации бесплатны с Adobe ID, без отчислений, в личных, коммерческих и некоммерческих проектах, в том числе в играх [сниппет, официальный FAQ отдал 403].
- Нельзя распространять сырые файлы персонажей и анимаций, в том числе в наборах ассетов для движков. Указывать автора не нужно. Это из ответа на форуме сообщества от 29.09.2022, автор не помечен как сотрудник Adobe — **не первоисточник**.
- На практике: в собранной игре можно. Сырые FBX в публичный репозиторий класть нельзя.
- Список персонажей требует входа. Есть ли там рыцарь или паладин — не проверено.
- Осторожно с CC-BY моделями «rigged in Mixamo» (1.1, 1.2): если в файле лежит анимация Mixamo, это, вероятно, те же сырые файлы Mixamo — **мой вывод**.

## 2. Скелет или нежить

- 2.1 **Skeleton animated** (danielmclogan) — https://sketchfab.com/3d-models/skeleton-animated-9210377c7a514cf6b48a31b9d3991ff3
  - **CC-BY 4.0**, проверено на странице и в API.
  - «Скелет-воин», сделан для дипломной работы по анатомии скелета. Значит, пропорции, вероятно, анатомические — не видел.
  - ~6,8k треугольников, 1 материал, 1 текстура. Разрешение, форматы, размер: не указано.
  - 1 анимация, значит риг есть. Скелет не указан, вероятно свой. Доспехов, видимо, нет.
- 2.2 **Cursed Undead Soldier Rig** (SuperKapoo913) — https://sketchfab.com/3d-models/b2e39de76b834d978adee5716aec814d
  - **CC-BY** (API). 16,7k граней, 5 материалов, 12 текстур.
  - Риг Blender, свой, кости не указаны. Есть симуляция ткани — в Unity не перенесётся.
  - Нежить в доспехе. Отдельный шлем: не указано. Размер, форматы: не указано.
- 2.3 **Ancient Undead Egyptian Warrior Rigged Animated** (fabip) — https://sketchfab.com/3d-models/250d1e5c12ae413884813bb25860ef9d
  - **CC-BY** (API). 10k граней, 1 материал, 1 текстура. «game-ready», риг и анимация. Тип скелета не указан.
  - Египетская тема — хуже подходит к европейскому мраку.
- 2.4 **Skeleton warrior** (Ron.Edelstein) — https://sketchfab.com/3d-models/b3f782b3d81d4875b7292bc1b4e95b6d
  - **CC-BY** (API). 21,8k граней, 4 материала, **0 текстур**.
  - **Без рига**, в T-позе. Можно отригить авторигом Mixamo или в Blender — тогда кости полностью наши.
- 2.5 **Skeleton Warrior with Shield and Sword** (Stuffin3D) — https://sketchfab.com/3d-models/18078e10e3cd4e09ba3edaa3d591d116
  - **CC0** (API). GLB, ~30k треугольников, 2K PBR. **Без рига. Сделан ИИ.** Щит и меч, вероятно, слиты с телом.
- 2.6 Quaternius: Zombie Apocalypse Kit (https://quaternius.com/packs/zombieapocalypsekit.html) и Animated Zombie Pack (https://quaternius.com/packs/animatedzombie.html) — **CC0**, проверено. Лоуполи, стилизованные.
- 2.7 Quaternius **Bestiary – Dungeon Monsters Kit** — https://quaternius.itch.io/bestiary-dungeon-monsters-kit. Лицензия **QAL** (https://quaternius.com/license.html): коммерция без указания автора, но **нельзя распространять ассеты отдельными файлами**, даже изменёнными. В публичном репозитории — вероятно нарушение. Humanoid-риг, 45 МБ (стандартный уровень). Есть ли там скелет — не указано. Стилизованный.
- 2.8 OpenGameArt [все сниппет]: «Skeleton with rig» (CC0, .blend ~1,7 МБ, https://opengameart.org/node/4257), «Skeleton Warrior» (CC-BY 3.0, без UV, https://opengameart.org/content/skeleton-warrior), «Skeleton Outlaw 3D Character» (CC0, FBX, https://opengameart.org/node/89457).
- Отклонено: «Walking zombie» от аккаунта «mixamoanimations» на Sketchfab — похоже на перезалив Mixamo, метка CC-BY сомнительна. KayKit Skeletons — CC0, но чиби, как то, что уже есть.

## 3. Архитектура подземелья и реквизит

Главное: реалистичный CC0-реквизит есть только у Poly Haven. **Стен, полов, колонн, факелов, жаровен и решётки у Poly Haven нет.** Мрачные стены и решётка нашлись только как CC-BY на Sketchfab.

- 3.1 **Poly Haven, модели** — https://polyhaven.com/models
  - **CC0**, проверено: https://polyhaven.com/license («Our assets are all licensed as CC0»).
  - Форматы: blend, glTF, FBX, USD. Текстуры 1k/2k/4k/8k.
  - Размер: Barrel_01 в 2k glTF — ~2,4 МБ. FBX 2k с PNG — ~15 МБ.
  - Реалистичные, сканы или PBR. Не модульные.
  - Что есть (полигоны / макс. текстура):
    - бочки: Barrel_01 (2 682 / 8k), Barrel_02 (2 688 / 8k), barrel_03 (1 473 / 4k), wine_barrel_01 (10 820 / 8k);
    - ящики: wooden_crate_01 (6 576 / 8k), wooden_crate_02 (5 176 / 8k), old_military_crate (10 476 / 8k);
    - сундук: treasure_chest (103 330 — тяжёлый);
    - вёдра: wooden_bucket_01, wooden_bucket_02;
    - свет: wooden_lantern_01 (8 321), wooden_candlestick (3 328), stone_fire_pit (3 887) — замена жаровне;
    - ворота: large_iron_gate (38 140, кованые двустворчатые, не решётка), large_castle_door (12 640);
    - оружие и щит: ornate_medieval_dagger, ornate_medieval_mace, ornate_war_hammer, kite_shield.
  - Страница модели: `https://polyhaven.com/a/<id>`. Список взят из API, каждую страницу не открывал.
  - Poly Haven запрещает автоматическое скачивание без разрешения — качать руками.
- 3.2 **Modular Dungeon Props** — https://sketchfab.com/3d-models/modular-dungeon-props-62ccabc4e78b4822ac8c5af74fe9c66a
  - **CC-BY 4.0** (API).
  - 12 игровых кусков, всего 14 412 треугольников: полы, стены, колонна, держатель факела, **решётка**, ниши со свечами, коридор, лестница, алтарь.
  - Трим-лист кирпича, атлас, ржавый металл, дерево. 19 текстур, 5 материалов. Разрешение не указано.
  - Модульный, пивоты «под сетку Unity и Unreal». Шаг сетки не указан. Размер: не указано.
  - **Лучшее одно попадание по архитектуре и решётке.**
- 3.3 **Medieval Underground Dungeon - Modular Asset Kit** — https://sketchfab.com/3d-models/medieval-underground-dungeon-modular-asset-kit-4cf57713a01a443b988f5a9ef5c1eda0
  - **CC-BY 4.0** (API). 276 768 треугольников на весь набор, 21 текстура, PBR metalness.
  - Коридоры, повороты, перекрёстки. Теги dark, prison, torch, chest. По описанию «грязное подземелье». Размер и сетка: не указано.
  - Альтернатива: **Dungeon Tileset** — https://sketchfab.com/3d-models/dungeon-tileset-51a1f8f632e84536bc8e502e6efb9e4a, CC-BY 4.0, 564k треугольников, факелы, двери, стоки.
- 3.4 **Modular Medieval Wall - Realistic** — https://sketchfab.com/3d-models/modular-medieval-wall-realistic-57d7d35a67bc46f089b98d064ec44c53
  - **CC-BY 4.0** (API). 67 749 треугольников, 48 текстур, 17 материалов. Теги gate, torch, firepit, door.
  - Сделан на основе чужой модели «Modular Medieval Walls» (https://sketchfab.com/3d-models/modular-medieval-walls-c67ba1ad848d4f7ca7b83b944ff6631c). Её лицензию **не проверял**.
  - Отдельная колонна: **Medieval Stone Pillar – Game Ready Prop** — https://sketchfab.com/3d-models/medieval-stone-pillar-game-ready-prop-dac58dfe98d34dafbbeae4c45d23c926, CC-BY 4.0, 24 768 треугольников, PBR.
- 3.5 Факелы и жаровни (Sketchfab, все **CC-BY 4.0**):
  - **Medieval Wall Torch** — https://sketchfab.com/3d-models/medieval-wall-torch-77db436da2844cbfb4dde0bb9b396835. 1 748 треугольников, теги photoreal, weathered.
  - **Medieval brazier** — https://sketchfab.com/3d-models/medieval-brazier-22357284793a44e7848c241f5e5816f3. 5 132 треугольника, ржавый, PBR 1024×1024.
  - Висячая жаровня `87493526896e4c59bb0c41912b62238a` (7 466) и Brazier_short `7e9e83d1abc24113adec8b9c1ec3a7bb` (1 420) — CC-BY только по поиску API, страницы не открывал.
- 3.6 Решётка: «Portcullis» `976a3f158bcb4f4ea90f18d1fa78ca0c` (300 треугольников) и «castle-portcullis» `f7c8b10b044143e9a3c46b31175cd1ed` (4 270) — CC-BY по поиску API, страницы не открывал.
- 3.7 CC0, но не реализм:
  - Quaternius **Modular Dungeons** — https://quaternius.com/packs/modulardungeon.html. CC0, проверено. FBX/OBJ/Blend, 48 моделей, **без текстур**, лоуполи. Можно как заготовку геометрии под текстуры из раздела 4 — **мой вывод**.
  - Kenney **Modular Dungeon Kit** — https://www.kenney.nl/assets/modular-dungeon-kit. CC0, проверено. 40 моделей. Стиль, скорее всего, стилизованный — не видел.
- Отклонено:
  - ShareTextures (реалистичные жаровни, например https://www.sharetextures.com/models/equipments/3d-brazier-1). Лицензия https://www.sharetextures.com/p/license — «Custom CC0 … with specific restrictions»: нельзя распространять ассеты на других сайтах, в плагинах и сборках без письменного разрешения. Не равноценно CC0.
  - Sketchfab с NC: «Cradle Tower Entrance», «Modular dungeon mini kit | Handpainted PBR», «Medieval Torch - Free».
  - ИИ-реквизит от Stuffin3D (CC0, ~30k треугольников) — не рекомендую.
  - OpenGameArt «Medieval Dungeon Modular Base Kit» (CC-BY 4.0, сетка 2 м, glTF, 33,1 МБ) [сниппет], «dungeon building kit» (CC0) [сниппет].

## 4. PBR-текстуры: камень, металл, дерево

Для Standard-шейдера Unity: нормаль нужна в OpenGL-виде (+Y). Шероховатость надо инвертировать в гладкость и положить в альфу карты metallic.

- 4.1 **Poly Haven** — https://polyhaven.com/textures
  - **CC0**, проверено: https://polyhaven.com/license. Указывать автора не нужно. Рендеры, логотипы и текст сайта — не CC0.
  - 1k/2k/4k/8k, у некоторых 16k. JPG, PNG, EXR.
  - Карты: Diffuse, **nor_gl** (OpenGL — годится для Unity сразу), nor_dx, Rough, AO, Displacement, упакованная `arm`. Отдельная Metal — только у части металлов.
  - Размер набора 2K JPG (Diffuse, nor_gl, Rough, AO, Displacement), из API: castle_brick_07 ~10 МБ, old_planks_02 ~6 МБ, rusty_metal_04 ~15 МБ с Metal.
  - **Лучший источник**: CC0, нормаль GL, размеры по файлам.
- 4.2 **ambientCG** — https://ambientcg.com
  - **CC0 1.0**, проверено: https://docs.ambientcg.com/license/. Прямо разрешено класть файлы в игру.
  - Один ZIP на разрешение, 1K/2K/4K/8K, JPG или PNG. Color, Normal, Roughness, Displacement, плюс Metalness или AO.
  - Есть ли в ZIP NormalGL — **не проверено**. Размер ZIP 2K JPG: 7–33 МБ.
- 4.3 **cgbookcase** — https://www.cgbookcase.com/textures/
  - **CC0 1.0**, указано на странице каталога. Отдельной страницы лицензии нет.
  - Разрешение зависит от текстуры (Stone Wall 01 — до 2K, Old Iron 01 — до 4K). **Нормали только DirectX** — надо переворачивать зелёный канал.
- 4.4 ShareTextures — лицензия с ограничениями, см. 3.7. Не рекомендую.

Конкретные текстуры (Poly Haven: `https://polyhaven.com/a/<id>`; ambientCG: `https://ambientcg.com/view?id=<id>`, размер — ZIP 2K JPG):

| Материал | Кандидат | Макс. разрешение | Размер |
|---|---|---|---|
| Каменная стена | Poly Haven castle_brick_07 | 8k | ~10 МБ (2K) |
| | Poly Haven rough_block_wall | 8k | не проверял |
| | ambientCG Bricks089 (теги dark, medieval) | 8K | 16,4 МБ |
| Каменный пол | Poly Haven cobblestone_floor_001 | 8k | не проверял |
| | ambientCG Tiles130 (castle, medieval, broken) | 8K | 13,0 МБ |
| | ambientCG PavingStones131 | 8K | 32,9 МБ |
| Ржавый металл | Poly Haven rusty_metal_04 (есть Metal) | 16k | ~15 МБ (2K) |
| | Poly Haven rusty_metal_02 | 8k | ~6,4 МБ (2K) |
| | ambientCG Metal055B | 8K | 14,4 МБ |
| Потёртая сталь | ambientCG Metal021 | 8K | 21,7 МБ |
| | cgbookcase old-iron-01 | 4K | не указано |
| Старые доски | Poly Haven old_planks_02 | 8k | ~6 МБ (2K) |
| | Poly Haven medieval_wood | 8k | не проверял |
| | ambientCG Planks039 | 8K | 12,2 МБ |
| Балки | Poly Haven beam_wall_01 | 8k | не проверял |

---

## Рекомендация: что скачать первым

1. **Текстуры Poly Haven, 2K JPG**: castle_brick_07 (~10 МБ), old_planks_02 (~6 МБ), rusty_metal_04 (~15 МБ), cobblestone_floor_001 (размер не проверял, ориентир ~10 МБ). Всего ~40 МБ. Почему: CC0, нормаль GL, без рига и без риска. Сразу меняет стены, пол, двери и металл на уже готовой геометрии. Подходит под работу соседней сессии со светом и материалами.
2. **Реквизит Poly Haven, 2K glTF**: Barrel_01 (~2,4 МБ), wooden_crate_01, wooden_lantern_01, stone_fire_pit, large_iron_gate (размеры этих — не проверял, ориентир несколько МБ каждый). Почему: CC0, реализм, низкий риск, бочки и ящики уже нужны как физические предметы.
3. **Рыцарь «Medieval Knight | Sculpture | Game ready»** (Sketchfab, CC-BY, ~41,7k граней, размер не указан). Почему: реалистичный и, по словам автора, со скелетом Mixamo — ложится на наши кости по таблице раздела 0. Запас: «Warrior» (1.3) по стилю, «Portuguese Knight» (1.2) — точно Mixamo-риг. Нужен вход на Sketchfab и файл с авторами.

Следом: архитектура «Modular Dungeon Props» (3.2, CC-BY, размер не указан) — стены, колонна, решётка, держатель факела одним набором. Для нежити — «Skeleton animated» (2.1, CC-BY).

Для CC-BY нужен файл с авторами (например `CREDITS.md`) и в репозитории, и в игре.

### Проверка первой тройки (18 декабря, вечер)

Перепроверено по первоисточникам. Ничего не скачано: размеры взяты из списка файлов Poly Haven (`https://api.polyhaven.com/files/<имя>`), лицензия Sketchfab — из его API.

1. **Текстуры Poly Haven, 2K JPG, все карты** (цвет, нормаль GL, шероховатость, arm, AO, высота; у металла ещё металличность):

   | Текстура | Размер |
   |---|---|
   | castle_brick_07 | 11,4 МБ |
   | cobblestone_floor_001 | 8,9 МБ |
   | old_planks_02 | 6,8 МБ |
   | rusty_metal_04 | 18,0 МБ |
   | **всего** | **45,1 МБ** |

   Без карты высоты и AO выходит меньше. Лицензия **CC0** для всех ассетов сайта: https://polyhaven.com/license («You can use our assets for any purpose», автора указывать не нужно).
2. **Реквизит Poly Haven, 2K glTF** (с текстурами):

   | Модель | Размер |
   |---|---|
   | Barrel_01 | 2,4 МБ |
   | wooden_crate_01 | 8,3 МБ |
   | wooden_lantern_01 | 14,0 МБ |
   | stone_fire_pit | 9,6 МБ |
   | large_iron_gate | 8,8 МБ |
   | **всего** | **43,1 МБ** |

   Лицензия **CC0** (та же страница).
3. **«Medieval Knight | Sculpture | Game ready»** (Sketchfab `6cdd055b4afa41eb9360dbbfe75c7f10`).
   - Лицензия в API: «CC Attribution» (CC-BY 4.0) — **нужно указать автора**.
   - 41 654 грани, 1 анимация, скачивание разрешено.
   - **Размер без входа на Sketchfab не виден.**
   - Превью посмотрено глазами: реалистичный рыцарь в латах с закрытым шлемом, кольчуга под юбкой, потёртый металл — именно то, что нужно для вида Exanima.
   - Скелет — Mixamo по словам автора, не проверено.

Для сравнения, тоже CC-BY и тоже без размера: «Warrior» (`5faf9bb957834d038756c33a28c6e00d`, 68 280 граней) и «Portugese Knight» (`c6d8bbbac877415ead6757d3e42208fc`, 14 660 граней).

Если нужен только CC0, без указания авторов, то первая тройка — пункты 1 и 2 и отдельно сундуки, жаровни и решётки Poly Haven. Реалистичного CC0-человека в доспехах с ригом не найдено.

## Что не проверено

- Внешний вид всех кандидатов. Картинок не видел.
- Для всех моделей Sketchfab: форматы в архиве, размер скачивания, разрешение текстур, список костей, отдельный ли шлем.
- Что у 1.1 скелет именно Mixamo (вывод из слов автора про анимацию).
- Официальные условия Mixamo — FAQ Adobe отдал 403. Всё про Mixamo — по сниппету и ответу на форуме.
- OpenGameArt целиком — 403 на всех страницах.
- MakeHuman: лицензия пользовательских ассетов (сниппет).
- Quaternius «Ultimate Modular Men» — страница не найдена (404 по угаданному адресу).
- Есть ли скелет в Quaternius Bestiary.
- Лицензия базовой модели «Modular Medieval Walls» под 3.4.
- Страницы висячей жаровни, Brazier_short и двух решёток (3.5, 3.6) — только поиск API.
- ambientCG: есть ли NormalGL в ZIP.
- Poly Haven: размеры rough_block_wall, cobblestone_floor_001, medieval_wood, beam_wall_01 и большинства моделей; порядок каналов в `arm`.
- Публичный ли наш репозиторий. От этого зависит, можно ли класть туда Mixamo и QAL-файлы.
