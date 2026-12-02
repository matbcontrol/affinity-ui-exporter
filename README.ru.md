# Unity UI Exporter for Affinity

Переносит экраны интерфейса из [Affinity by Canva](https://www.affinity.studio/) в Unity (uGUI) так, чтобы они выглядели как в Affinity:

- **текст остаётся живым** (`TextMeshProUGUI`): контент, шрифт, размер, цвета фрагментов, трекинг, выравнивание, отступы абзацев, тень, свечение и обводка;
- **декор запекается рендером самой Affinity**: рамки, орнаменты, свечения, рисованные текстуры и всё с особыми режимами наложения. Запекание идёт при каждом экспорте из векторного исходника в выбранном масштабе;
- **иерархия и позиции** повторяют документ, у каждого элемента есть стабильный id (`AffinityNode.id`), который переживает повторный экспорт;
- **Linear-проекты на URP** смешивают UI как Affinity (в sRGB) с помощью фичи из пакета.

[English version](README.md)

> **Статус: 0.1, экспериментальная версия.** Проверено на Affinity 3.3.3 под Windows и Unity 6000.0 и 6000.3 (встроенный пайплайн и URP 17). Формат `.affui` ещё может меняться. См. [Ограничения](#ограничения).

Проект не связан с Canva. Affinity — товарный знак Canva.

## Как это работает

1. Скрипт внутри Affinity (JavaScript SDK, Affinity 3.3+) обходит слои, оставляет текст живым, остальное собирает в «прогоны» по порядку слоёв и просит Affinity отрендерить каждый в PNG. Рядом пишется `.affui` (раскладка в JSON), а в каждый экспортированный слой записывается тег `unity.id`.
2. Пакет для Unity импортирует `.affui` как префаб (ScriptedImporter): `Image` для запечённых прогонов, `TextMeshProUGUI` для текста, `RectTransform` по раскладке документа.
3. Рядом с каждым `.affui` лежит обычный `<Экран>.prefab`, который синхронизируется с макетом: объекты сопоставляются по id, поэтому повторный экспорт обновляет позиции, спрайты и тексты, а работа программистов в **Prefab Variant** остаётся на месте, даже если дизайнер переименовал, переставил или перегруппировал слои.

Подробности и формат файла: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (на английском).

## Состав

| Путь | Что это |
|---|---|
| `affinity/exporter/export-to-unity.js` | экспортёр, запускается внутри Affinity 3.3+ |
| `affinity/samples/create-demo-screen.js` | создаёт демо-документ для сэмпла пакета и тестов |
| `unity/com.matbcontrol.affinity-ui-exporter/` | пакет для Unity (UPM): импортёр `.affui`, шейдеры, инструменты шрифтов, фича для URP, сэмпл «Demo Screens» и EditMode-тесты |
| `unity/harness/` | batchmode-харнесс: импорт бандла и рендер префаба в PNG |
| `tools/affinity-mcp.mjs` | клиент MCP-сервера Affinity, запускает скрипты Affinity из терминала |
| `tools/png-*.mjs` | проверка PNG и сравнение рендеров |

## Экспорт из Affinity

Экспортёр — один файл, `affinity/exporter/export-to-unity.js`.

**Из терминала через MCP-сервер Affinity** (проверено): включить **Settings → Model Context Protocol → Enable Affinity MCP** и **Access files on your Desktop**, открыть документ и выполнить:

```powershell
node tools/affinity-mcp.mjs run affinity/exporter/export-to-unity.js
```

**Из панели Scripts в Affinity** (ещё не проверено): включить **Settings → Scripting → Enable Affinity Scripting** и **Access the file system**, добавить скрипт в библиотеку и запустить при открытом документе.

**Экраны.** Каждый видимый артборд текущего разворота становится отдельным экраном с координатами от угла артборда; его заливка становится нижним слоем. Документ без артбордов — один экран (весь разворот). Слои на монтажном столе вне артбордов не экспортируются (результат их перечисляет).

Результат лежит в `Рабочий стол/AffinityExport/<Документ>/`, по паре файлов на экран:
- `<Экран>.affui` — раскладка (JSON);
- `<Экран>_assets~/` — запечённые PNG, `_preview.png` (эталонный рендер всего экрана) и `_mock_*.png` (подложки). Имя папки заканчивается на `~`, поэтому Unity не импортирует её сама.

Экспортёр записывает в слои тег `unity.id`, после этого документ становится изменённым. **Сохраните его**, чтобы ID сохранились.

Шрифты документа должны быть установлены на машине, где идёт экспорт. Если шрифта нет, Affinity молча рисует заменой, и превью с запечённым текстом получаются не тем шрифтом. Экспортёр это проверяет: в результате есть список `missingFonts`, а в отчёте `.affui` будет ошибка, которую Unity покажет при импорте.

Настройки задаются в начале скрипта (`CONFIG`): `bakeScale`, `documentTitle`, `exportName` (имя папки и имя экрана у документа без артбордов), `artboards` (имена артбордов для экспорта; по умолчанию все), `writeIds`, `outFolder`.

Слои с режимами наложения вроде Overlay рендерятся всем экраном с ненадолго скрытыми остальными слоями, поэтому фон документа должен быть прозрачным (настройки документа); если это не так, экспортёр сообщит.

### Теги в именах слоёв

| Тег | Действие |
|---|---|
| `[mock]` | не экспортировать (подложка, референс) |
| `[bake]` | запечь, даже если это текст |
| `[live]` | оставить текст живым, даже если TextMeshPro не повторит его эффекты |

Что делается автоматически:
- полноэкранные растры внизу экрана считаются подложкой;
- текст с эффектами, которые TextMeshPro не повторит (градиент, внутренняя тень, внутреннее свечение, особый режим наложения), запекается;
- группы с масками, коррекциями или эффектами запекаются целиком, а отчёт сообщает, если внутри был текст.

## Импорт в Unity

Требования: Unity 6000.0 или новее, `com.unity.ugui` 2.0 (TextMesh Pro входит в него).

1. Установить пакет: **Window → Package Manager → + → Install package from git URL** с адресом
   `https://github.com/matbcontrol/affinity-ui-exporter.git?path=/unity/com.matbcontrol.affinity-ui-exporter`
   (или **Install package from disk** и выбрать `package.json`).
2. Импортировать TMP Essential Resources, если в проекте их ещё нет.
3. **Tools → Affinity UI Exporter → Import Bundle Folder...** и выбрать папку экспорта. Она скопируется в `Assets/AffinityUI/<Документ>/`, и рядом с каждым `<Экран>.affui` появится `<Экран>.prefab`.
4. Поставить префаб под Canvas с `CanvasScaler` (Scale With Screen Size, reference resolution равен размеру документа).
5. Шрифты: положить TTF/OTF в проект, выделить их и выбрать **Assets → Affinity UI Exporter → Create TMP Font Asset and Map Entry**. Рядом появится динамический SDF-ассет с PostScript-именем шрифта, имя пропишется в Font Map (`Assets/AffinityUI/AffinityFontMap.asset`), начертания одного семейства свяжутся между собой (жирное слово внутри обычного текста возьмёт настоящий Bold), и все `.affui` переимпортируются. Без записи в карте импортёр ищет TMP-ассет по PostScript-имени, затем по семейству, а если не найдёт, берёт запасной шрифт и пишет предупреждение.
6. Логику писать в **Prefab Variant** от `<Экран>.prefab`. Найти элемент из кода можно по `AffinityNode.id`.

### Повторный экспорт и Prefab Variant

Каждый импорт `.affui` обновляет `<Экран>.prefab` на месте, сопоставляя объекты по `AffinityNode.id` (тег `unity.id`, который экспортёр хранит в каждом слое Affinity):

- **Обновляется из макета:** имена объектов, порядок и родители, раскладка `RectTransform`, компоненты `Image`, `TextMeshProUGUI` и `CanvasGroup`. Новые слои добавляются, удалённые удаляются вместе со всем, что под ними.
- **Сохраняется:** всё, что сделано в Prefab Variant (изменённые свойства, добавленные компоненты и дочерние объекты, включённость), а также компоненты и объекты, добавленные прямо в базовый префаб.

Правки переживают переименование, перестановку и перегруппировку слоёв, потому что id не меняется. Копия слоя в Affinity при следующем экспорте получает новый id. Тесты пакета проверяют это на варианте и изменённом повторном экспорте.

### Сэмпл Demo Screens

**Window → Package Manager → Unity UI Exporter for Affinity → Samples → Demo Screens → Import** копирует в проект экспорт демо-документа (два артборда: экран и всплывающее окно) и создаёт префаб для каждого. Он сделан скриптом `affinity/samples/create-demo-screen.js`, который строит тот же документ в Affinity (шрифт Roboto), так что весь путь можно пройти самому.

### Linear color space и URP

Affinity смешивает слои в sRGB. В Linear-проекте Unity смешивает в линейном пространстве, поэтому полупрозрачный и аддитивный UI (свечения, лучи, тени текста) получается другой яркости. Для URP в пакете есть `AffinityGammaUIFeature`:

1. **Tools → Affinity UI Exporter → Set Up Gamma UI for URP.** Команда добавляет фичу во все Universal Renderer, на которые ссылаются пайплайн-ассеты проекта, и убирает слой `UI` из их Transparent Layer Mask.
2. Canvas в режиме **Screen Space - Camera** (или World Space) на слое `UI`; объекты импортированных префабов уже на нём. Работает и с одной камерой, и со стеком «основная камера + Overlay-камера для UI»; в стеке у основной камеры слой `UI` надо выключить в Culling Mask. Canvas в режиме Screen Space - Overlay URP рисует сам, фича его не затрагивает.

Фича рисует слои `UI` в отдельный 8-битный буфер с sRGB-значениями. В этот момент шейдеры пакета («Affinity UI Exporter/Blend» на картинках, «Affinity UI Exporter/TMP SDF» на тексте) перекодируют входные цвета в sRGB, и всё смешивание идёт в gamma. Затем буфер накладывается на кадр тоже в sRGB, по умолчанию после пост-обработки. Вне фичи оба шейдера ведут себя как `UI/Default` и мобильный SDF-шейдер TextMesh Pro. В Gamma-проектах фича ничего не делает.

## Ограничения

- Экспортируется только текущий разворот (у многостраничных документов — один разворот за экспорт).
- Всё привязано к левому верхнему углу родителя; растягивания и 9-slice пока нет.
- Векторные фигуры запекаются в спрайты (в масштабе `bakeScale`), а не воссоздаются живыми векторами.
- Повёрнутый или наклонённый текст экспортируется без поворота.
- TextMesh Pro не рисует лигатуры («ffi», «fl»), поэтому строка с лигатурой в Unity получается чуть другой длины.
- Разные семейства шрифтов внутри одного текстового слоя рисуются шрифтом первого фрагмента (веса и курсив одного семейства работают).
- Текст в рамке: первая базовая линия ставится на высоте заглавной буквы от верха рамки. Это замерено на одном документе; настройку рамки «первая базовая линия» SDK не отдаёт.
- Gamma-UI в URP: Screen и Multiply прямо над 3D-сценой (без UI-фона под ними) приближённые; HDR-значения сцены под UI обрезаются до 1; сторонние UI-шейдеры в буфере смешиваются линейно.
- Проверено только под Windows.

В планах: диалог настроек в Affinity, якоря и 9-slice, символы как вложенные префабы, атласы текстур, живые векторы, macOS.

## Тесты

В пакете есть EditMode-тесты: они импортируют сэмпл Demo Screens и сверяют каждый префаб с его `.affui`. Чтобы их запустить, добавьте пакет в `testables` в `Packages/manifest.json` проекта:

```json
"testables": [ "com.matbcontrol.affinity-ui-exporter" ]
```

и откройте **Window → General → Test Runner → EditMode**, либо из терминала:

```powershell
& "<Unity>EditorUnity.exe" -batchmode -projectPath <project> -runTests -testPlatform EditMode -testResults results.xml
```

В проекте должны быть TMP Essential Resources (для запасного шрифта).

## Проверка в batchmode (визуальное сравнение)

```powershell
& "<Unity>\Editor\Unity.exe" -batchmode -projectPath <test-project> -executeMethod AffuiTestHarness.Setup -logFile setup.log
```

```powershell
& "<Unity>\Editor\Unity.exe" -batchmode -projectPath <test-project> -executeMethod AffuiTestHarness.Run -affuiBundle <bundle-folder> -affuiOut <out-dir> -affuiFonts Assets/Fonts [-affuiLinear] [-affuiUrp off|gamma] -logFile run.log
```

```powershell
node tools/png-compare.mjs <bundle>\<Screen>_assets~\_preview.png <out-dir>\<Screen>_with_mock.png out\cmp 0.25
```

Файлы харнесса кладутся в `Assets/Editor/` тестового проекта; `AffuiUrpHarness.cs` требует URP в этом проекте.

## Лицензия

MIT, см. [LICENSE](LICENSE). `TMP_SDF_Affinity.shader` создан на основе шейдера TextMesh Pro и распространяется по Unity Companion License, см. [THIRD-PARTY-NOTICES.md](unity/com.matbcontrol.affinity-ui-exporter/THIRD-PARTY-NOTICES.md).
