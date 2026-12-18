<p align="center">
  <a href="https://slitvin12.github.io/ClassicSlimes/"><img src="docs/media/banner.webp" width="100%" alt="Classic Slimes 1.4.1 — мод для Slime Rancher 2"></a>
</p>

<p align="center">
  <a href="https://github.com/slitvin12/ClassicSlimes/releases/download/v1.4.1/ClassicSlimes-1.4.1-with-CottonForge-0.3.3.zip"><img src="docs/media/btn-download.png" width="35%" alt="Скачать Classic Slimes v1.4.1 с CottonForge"></a>
  <a href="https://slitvin12.github.io/ClassicSlimes/#watch"><img src="docs/media/btn-watch.png" width="26%" alt="Смотреть трейлер, 40 секунд"></a>
  <a href="https://slitvin12.github.io/ClassicSlimes/"><img src="docs/media/btn-site.png" width="29%" alt="Открыть сайт мода"></a>
</p>

<p align="center">
  <strong>Пять слаймов из первой части, 63 ларго, три гордо и целый остров для Slime Rancher 2.</strong><br>
  <a href="#установка">Установка</a> · <a href="https://slitvin12.github.io/ClassicSlimes/#updates">Обновления 1.4.1</a> · <a href="docs/MANUAL.md">Полное руководство</a> · <a href="https://slitvin12.github.io/ClassicSlimes/?lang=en" lang="en">English</a>
</p>

## Остров Классики

Выйди из стеклянного купола Оранжереи и дойди до юго-западного утёса. Светящаяся арка над морем перенесёт тебя в **Бухту Прибытия**. На площади есть обратный портал.

<p align="center">
  <a href="https://slitvin12.github.io/ClassicSlimes/#trailer"><img src="docs/media/portal.webp" width="49%" alt="Портал на юго-западном утёсе у Оранжереи"></a>
  <a href="https://slitvin12.github.io/ClassicSlimes/#guide"><img src="docs/media/friends.webp" width="49%" alt="Пять вернувшихся слаймов на закате"></a>
</p>

Найди два узла карты и нажми **E** рядом с каждым. На карте **M** откроются шесть биомов острова. В руинах можно выменять фрукт на фазовый лимон, а в каньоне — наперегонки с ртутными слаймами пролететь через десять энерговрат.

## Слаймопедия

| Слайм | Где искать на острове | Совет для ранчо |
| :--- | :--- | :--- |
| <img src="docs/media/icon-glitch.webp" width="40" alt="" align="absmiddle"> **Глючный** | Аномальное Ущелье Глитча | Смотри на улыбку. Вакпак раскроет маскировку и выдаст награду. |
| <img src="docs/media/icon-quantum.webp" width="40" alt="" align="absmiddle"> **Квантовый** | Древние Квантовые Руины | Следи за кормушкой. Голодный слайм может поменяться местами с копией за стеной. |
| <img src="docs/media/icon-mosaic.webp" width="40" alt="" align="absmiddle"> **Мозаичный** | Хрустальная Вершина Мозаики | Берегись падающих искр. Любимое угощение — серебряный пастернак. |
| <img src="docs/media/icon-quicksilver.webp" width="40" alt="" align="absmiddle"> **Ртутный** | Каньонный Трек Ртути | Пройди за ним через энерговрата, чтобы ускориться и восстановить энергию. |
| <img src="docs/media/icon-rad.webp" width="40" alt="" align="absmiddle"> **Радиоактивный** | Изумрудный Рад-Кратер | Струя воды на время гасит зелёный купол. Захвати ока-оку. |

[Посмотреть каждого слайма в игре →](https://slitvin12.github.io/ClassicSlimes/#guide)

## Установка

Нужны **Slime Rancher 2 1.3.0** для Windows и [MelonLoader 0.7+](https://github.com/LavaGang/MelonLoader/releases). Устанавливать первую часть не требуется.

1. Закрой игру и сделай копию сохранений. Если уже есть папка `UserData\ClassicSlimes`, скопируй и её.
2. Установи MelonLoader. Запусти игру один раз и закрой, чтобы появилась папка `Mods`.
3. [Скачай ZIP с модом и CottonForge 0.3.3](https://github.com/slitvin12/ClassicSlimes/releases/download/v1.4.1/ClassicSlimes-1.4.1-with-CottonForge-0.3.3.zip) (26,7 МБ). Распакуй оба файла прямо в `Slime Rancher 2\Mods`. При обновлении замени старые версии.
4. Запусти игру. В первый раз создание ларго может занять ещё около десяти секунд.

```text
Slime Rancher 2/
└── Mods/
    ├── ClassicSlimes.dll
    └── CottonLibrary.dll
```

<details>
<summary><b>Как проверить, что мод загрузился?</b></summary>

В `MelonLoader\Latest.log` найди `Classic Slimes v1.4.1` и `CottonForge 0.3.3`. В папке `Mods` должна быть только одна версия `CottonLibrary.dll`. Контрольные суммы опубликованы в [SHA256SUMS.txt](https://github.com/slitvin12/ClassicSlimes/releases/download/v1.4.1/SHA256SUMS.txt).

</details>

<details>
<summary><b>Как играть вместе и с другими модами?</b></summary>

Кооператив работает через Lycoreia 2.0, 2.1.0-rc4 или 2.2.0-rc1. Установите мод у каждого игрока. Для телепортов на остров из меню подходит [Creator Toolkit 0.10.1+](https://github.com/slitvin12/SR2-CreatorToolkit). См. [совместимость и ограничения](docs/MANUAL.md#совместимость-с-другими-модами).

</details>

<details>
<summary><b>Что сохранить перед удалением?</b></summary>

Вернись в Оранжерею, закрой игру и скопируй сохранения вместе с `UserData\ClassicSlimes`. В этой папке отдельно хранятся позиция на острове и прогресс открытия карты. После сохранения без мода его слаймы, ларго, плорты и еда пропадут.

</details>

## Документация

[Обновления v1.4.1](https://slitvin12.github.io/ClassicSlimes/#updates) · [Изменения в 1.4.0](docs/MANUAL.md#новое-в-140) · [Механики](docs/MANUAL.md#что-добавлено) · [Известные проблемы](docs/MANUAL.md#известные-проблемы) · [Сборка из исходников](docs/MANUAL.md#сборка) · [Сообщить об ошибке](https://github.com/slitvin12/ClassicSlimes/issues)

---

Автор мода — [slitvin12](https://github.com/slitvin12). Classic Slimes — бесплатный неофициальный фанатский мод. Slime Rancher, персонажи и игровые материалы © Monomi Park. [Подробнее о материалах](docs/MANUAL.md#права).
