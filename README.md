# HorizonForge — скелет игры на BRUTAL

Стартовый скелет из плана проекта: тайловая станция в духе Space Station 13,
клиент-сервер с первого дня, серверный raycast-FOV («тени» из PR #77 Horizon-Dream).

Это **фаза 0** дорожной карты: серверная симуляция, сеть и модель видимости уже работают,
рендер временно выводится в консоль, окно открывается через BRUTAL (GLFW).
Vulkan-рендерер — фаза 1 (заготовка: `src/HorizonForge.Client/Render/VulkanRendererStub.cs`).

## Требования

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Windows или Linux (macOS — по заявлению BRUTAL поддерживается, окно через GLFW не требует GPU)
- Видеокарта с Vulkan 1.3 и свежими драйверами — понадобится с фазы 1 (рендерер)
- Доступ к nuget.org (пакеты `Ahwoo.Brutal.*`)

## Быстрый старт

Терминал 1 — сервер:

```bash
dotnet run --project src/HorizonForge.Server
# можно указать порт: dotnet run --project src/HorizonForge.Server 7777
```

Терминал 2 — клиент:

```bash
dotnet run --project src/HorizonForge.Client
# можно указать: dotnet run --project src/HorizonForge.Client 127.0.0.1 7777 Имя
```

Клиент откроет окно GLFW (проверка, что BRUTAL работает на твоей машине) и начнёт
рисовать станцию в консоли. Управление: **WASD / стрелки** — шаг на тайл.
За стенами — темнота: сервер не присылает тайлы вне FOV, это и есть raycast-тень.

Открой третий терминал и запусти второго клиента — игроки видят друг друга в FOV.

## Что уже работает

- Фиксированный серверный тик 10 Гц (аналог `world.tick_lag`), authoritative-сервер
- Генерация станции: корпус, отсеки, переборки, дверные проёмы, пилоны
- Raycast-FOV на 360 лучей: стена гасит луч, скрытые тайлы не отправляются
- Протокол TCP: `[длина 4Б BE][id 1Б][JSON]` — вход, снимок карты, тики, намерения
- Окно через `Ahwoo.Brutal.Glfw` (код из официального README BRUTAL)

## Структура

```
HorizonForge.sln
src/
  HorizonForge.Shared/        # общее: тайлы, карта, FOV, протокол, константы
    World/TileType.cs         # Space/Floor/Wall/Door + правило «стена = тень»
    World/TileMap.cs          # плотная сетка тайлов + снимок для сети
    World/WorldGen.cs         # детерминированная генерация станции
    Vision/FieldOfView.cs     # raycast-FOV (потомок HorizonShadows)
    Net/MessageFraming.cs     # фрейминг TCP-кадров
    Net/Protocol.cs           # записи сообщений JoinRequest/TickState/...
    Constants.cs              # тик, порт, радиус FOV
  HorizonForge.Server/        # authoritative-сервер: тики, сессии, видимость
    GameServer.cs             # accept-цикл + тик-цикл (движение, FOV, рассылка)
    PlayerSession.cs          # сессия игрока + сущность
    Program.cs
  HorizonForge.Client/        # окно BRUTAL/GLFW + консольный рендер (временно)
    ConsoleMapRenderer.cs     # рисует видимый срез в консоль
    Render/VulkanRendererStub.cs  # цель фазы 1 (TODO-заглушка)
    Program.cs                # подключение, окно, игровой цикл
```

## Куда расти (по плану проекта)

1. **Фаза 1 — рендер:** свопчейн и спрайт-батчер на `Ahwoo.Brutal.Vulkan.Abstractions`
   + `Ahwoo.Brutal.Vulkan.Vma`, шейдеры через `Ahwoo.Brutal.ShaderC`.
   Ориентир — сэмплы `samples/Hello` и `samples/Demo` в репозитории BRUTAL.
2. **Фаза 2 — сеть:** бинарный протокол, дельты тайлов вместо полного FOV-списка,
   импорт карт Horizon-Dream (`.dmm`); дальше — `Ahwoo.Brutal.RakNet`.
3. **Фаза 3 — тени как киллер-фича:** DDA-лучи, job system `Ahwoo.Brutal.Concurrency`,
   GPU-маска затенения в 2.5D-камере.
4. **Фаза 4 — интерактив:** двери, предметы, инвентарь, UI на `Ahwoo.Brutal.ImGui`.
5. **Фаза 5+:** атмосфера, контент, моддинг.

## Заметки

- **Пиннинг версий:** фреймворк молодой. После первого `dotnet restore` зафиксируй
  версии пакетов в csproj вместо `Version="*"` (см. вывод `dotnet list package`).
- **Отладка рендера (с фазы 1):** Vulkan SDK + validation layers,
  интеграция RenderDoc (`Ahwoo.Brutal.RenderDoc`).
- **Лицензия BRUTAL:** бесплатна для коммерческих игр, но требует атрибуции —
  копирайт BRUTAL в титрах, логотип перед геймплеем и NOTICE.txt рядом с билдом
  (для некоммерческих проектов требование логотипа можно снять по запросу).
- Вопросы по API — форумы https://forums.ahwoo.com/forums/brutal/ и Discord Ahwoo.

## Ссылки

- BRUTAL: https://ahwoo.com/brutal — исходники https://github.com/ahwootech/BRUTAL
- NuGet-профиль Ahwoo: https://www.nuget.org/profiles/Ahwoo
- План проекта (docx) — в комплекте поставки
