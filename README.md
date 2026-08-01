# RGB Telemetry Controller

Локальна Windows tray-програма для ASUS Aura SDK, яка показує телеметрію системи кольором підсвітки:

- фронтальна та внутрішня зони — максимальна температура між CPU Package і GPU Core;
- водоблок — загальне завантаження CPU;
- підсвітка відеокарти — завантаження GPU Core;
- `Mainboard_Master` — системна температура, якщо цю зону не вимкнено в конфігурації.

Програма не керує вентиляторами або помпою, не завершує сторонні RGB-процеси й не потребує мережі під час роботи.

## Передумови

- Windows x64;
- .NET 10 SDK для збирання (`dotnet --version` має починатися з `10.`);
- встановлений ASUS Aura SDK COM server `aura.sdk.1`;
- драйвер NVIDIA; NVML використовується лише як fallback, якщо LibreHardwareMonitor не надає GPU Core temperature/load;
- встановлений [PawnIO](https://pawnio.eu/) — LibreHardwareMonitorLib 0.9.6 читає температуру Intel CPU лише через його драйвер (власного ring0-драйвера вона більше не містить). Без PawnIO CPU Package недоступний навіть із правами адміністратора, і системна температура рахується лише за GPU Core;
- PowerShell із підвищеними правами лише для встановлення або видалення Scheduled Task.

## Збирання та перевірка

Виконуйте команди з кореня репозиторію:

```powershell
dotnet restore RgbTelemetryController.sln
dotnet build RgbTelemetryController.sln -c Release --no-restore
dotnet test RgbTelemetryController.sln -c Release --no-build --logger "console;verbosity=normal"
dotnet publish src\RgbTelemetryController.App\RgbTelemetryController.App.csproj `
  -c Release -r win-x64 --self-contained true -o artifacts\publish
```

Publish має містити `artifacts\publish\RgbTelemetryController.App.exe`. Це self-contained збірка: на цільовому ПК не потрібен окремо встановлений .NET runtime.

## Встановлення

Після перевірки publish відкрийте PowerShell із підвищеними правами та виконайте:

```powershell
.\scripts\install.ps1 -PublishDirectory .\artifacts\publish
```

Скрипт копіює тільки файли цього застосунку до `%LOCALAPPDATA%\Programs\RgbTelemetryController`, створює Scheduled Task `RgbTelemetryController` для поточного інтерактивного користувача з найвищими доступними правами та запускає її. Він не змінює iCUE, AURA, Armoury Crate, HWiNFO або драйвери NVIDIA.

## Перше налаштування каналів

Якщо мапінгу ще немає, застосунок запропонує `Identify ARGB channels`. Під час ідентифікації канали світяться так:

- Strip 1 — червоний;
- Strip 2 — зелений;
- Strip 3 — синій.

У діалозі виберіть фізичні канали для `Front`, `Water block` та `Internal zone`. Кожен канал можна призначити лише одній зоні. Після збереження застосунок відновлює обраний режим.

Якщо діалог закрито без збереження, застосунок продовжує перевіряти конфліктні RGB-процеси, але не вмикає `Dynamic` або `Interior only` без мапінгу. Режим `All off` доступний і до першого мапінгу: він вимикає LED на всіх перелічених Aura-пристроях.

Якщо кабелі було переставлено, відкрийте значок застосунку в notification area та знову виберіть `Identify ARGB channels`. Застосунок не вгадує новий мапінг автоматично.

## Режими

- `Dynamic` — усі зони показують свої метрики.
- `Interior only` — фронтальна зона вимкнена, внутрішні зони продовжують показувати телеметрію.
- `All off` — усі Aura-керовані LED, включно з GPU, материнською платою та трьома ARGB-каналами, чорні.

Останній режим зберігається одразу та відновлюється після наступного входу в Windows, включно з `All off`.

## Конфлікти та відсутні сенсори

Застосунок перевіряє наявність процесів `iCUE`, `Aura` й `ArmouryCrate`. Якщо один із них працює, RGB output призупиняється, Aura control звільняється, а в tray з'являється повідомлення. Сторонній процес ніколи не завершується автоматично. Після зникнення конфлікту керування відновлюється.

Відсутнє значення сенсора утримується до 10 секунд. Потім залежна зона стає тьмяно-фіолетовою. Нормальний колір повертається після двох послідовних валідних показників.

Якщо перелік Aura-пристроїв більше не відповідає збереженому мапінгу, застосунок звільняє Aura control, скидає мапінг і один раз показує дозволені та поточні назви пристроїв. Звичайне телеметричне підсвічування не відновлюється, доки `Identify ARGB channels` не збереже новий валідний мапінг.

## Дані та журнали

- конфігурація: `%LOCALAPPDATA%\RgbTelemetryController\config.json`;
- активний журнал: `%LOCALAPPDATA%\RgbTelemetryController\logs\controller.log`;
- архіви журналу: `controller.log.1` і `controller.log.2`.

Команда tray-меню `Open log` відкриває Explorer з вибраним активним журналом. Конфігурація записується атомарно; журнали обмежені за розміром і не повинні містити ім'я користувача, мережеві адреси, серійні номери або інвентар файлів.

Для ручного редагування JSON часові параметри мають безпечні межі: `SampleIntervalSeconds` і `SmoothingTimeConstantSeconds` — від `0.001` до `86400`, `SensorHoldSeconds` — від `1` до `86400`. Некоректна конфігурація переноситься до `config.invalid-*.json`, після чого створюються безпечні типові налаштування.

## Видалення

Відкрийте PowerShell із підвищеними правами:

```powershell
.\scripts\uninstall.ps1
```

Це прибирає Scheduled Task і файли встановленого застосунку, але залишає конфігурацію та журнали. Щоб явно видалити також налаштування й журнали:

```powershell
.\scripts\uninstall.ps1 -RemoveSettings
```

Скрипт видаляє лише каталог із валідним install marker і не видаляє програмне забезпечення ASUS, NVIDIA, Corsair або HWiNFO.

## Фізична перевірка

Після встановлення потрібно вручну підтвердити перелік Aura-пристроїв, однозначність червоного/зеленого/синього мапінгу, незалежну реакцію CPU/GPU load, системну температуру, обидва режими вимкнення, відновлення режиму після входу, конфлікт із iCUE/AURA та 10-секундний sensor-loss fallback. Автоматизовані тести не вважаються доказом цих фізичних перевірок.
