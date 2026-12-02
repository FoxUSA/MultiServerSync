using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using MultiServerSync.Core;
using MultiServerSync.Models;

namespace MultiServerSync.Services;

/// <summary>Раздел, открытый сейчас — от него зависит, что писать на ярлыках вкладок.</summary>
public enum AppSection
{
    Servers,
    Command,
    Files,
    Download,
    Explorer,

    /// <summary>«Мониторинг»: нагрузка одного сервера — процессор, память, диск, сеть. Вкладок нет.</summary>
    Monitor,
    Settings,
}

/// <summary>
/// Всё пользовательское состояние. Живёт в UserData и переживает полную замену папки Data.
/// Список серверов, избранные команды и история путей общие для всех вкладок;
/// отметки серверов, файлы и команда — у каждой вкладки свои.
/// </summary>
public sealed class AppState : ObservableObject
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    private bool _dirty;
    private bool _loading;

    /// <summary>Открытая вкладка копирования и открытая вкладка команды — у каждого раздела своя.</summary>
    private Workspace? _active;
    private Workspace? _activeCommand;
    private Workspace? _activeDownload;
    private Workspace? _activeExplorer;
    private Workspace? _activeMonitor;

    /// <summary>
    /// Вкладка «Команд», открытая до перехода в личные команды, и сама личная вкладка: на ленте
    /// только она; выйдем из этого вида — раздел снова на выбранной человеком вкладке.
    /// </summary>
    private Workspace? _commandBeforeJump;
    private Workspace? _jumpedTo;

    /// <summary>Личная вкладка, только что созданная кнопкой: уйдут с неё пустой — её как не было.</summary>
    private Workspace? _freshPersonal;
    private AppSection _section = AppSection.Servers;

    public static AppState Current { get; } = new();

    public ObservableCollection<ServerEntry> Servers { get; } = new();

    /// <summary>Вкладки раздела «Копирование».</summary>
    public ObservableCollection<Workspace> Workspaces { get; } = new();

    /// <summary>
    /// Вкладки раздела «Команда» — свои, с вкладками копирования не связаны: у каждой
    /// своя команда, свои отмеченные серверы и свой терминал.
    /// </summary>
    public ObservableCollection<Workspace> CommandTabs { get; } = new();

    /// <summary>Вкладки открытого раздела: на «Команде» — командные, в остальных — копирования.</summary>
    /// <summary>Вкладки раздела «Скачивание» — свои, отдельные от копирования и команды.</summary>
    public ObservableCollection<Workspace> DownloadTabs { get; } = new();

    /// <summary>Вкладки раздела «Проводник»: у каждой свой сервер, свои папки и параметры переноса.</summary>
    public ObservableCollection<Workspace> ExplorerTabs { get; } = new();

    /// <summary>Вкладки раздела «Мониторинг»: у каждой свой сервер (только один) и свой период.</summary>
    public ObservableCollection<Workspace> MonitorTabs { get; } = new();

    public ObservableCollection<Workspace> Tabs => TabsFor(_section);

    private ObservableCollection<Workspace> TabsFor(AppSection section) => section switch
    {
        AppSection.Command => CommandTabs,
        AppSection.Download => DownloadTabs,
        AppSection.Explorer => ExplorerTabs,
        AppSection.Monitor => MonitorTabs,
        _ => Workspaces,
    };

    /// <summary>Раздел, чьи вкладки сейчас в ленте: «Серверы» и «Настройки» показывают копирование.</summary>
    private AppSection TabSection =>
        _section is AppSection.Command or AppSection.Download or AppSection.Explorer or AppSection.Monitor ? _section : AppSection.Files;

    private AppSection SectionOf(Workspace workspace) =>
        ReferenceEquals(workspace, _serversDesk) ? AppSection.Servers
        : CommandTabs.Contains(workspace) ? AppSection.Command
        : DownloadTabs.Contains(workspace) ? AppSection.Download
        : ExplorerTabs.Contains(workspace) ? AppSection.Explorer
        : MonitorTabs.Contains(workspace) ? AppSection.Monitor
        : AppSection.Files;

    /// <summary>Все вкладки обоих разделов — для того, что касается каждой: серверы, наборы, занятость.</summary>
    public IEnumerable<Workspace> AllWorkspaces =>
        Workspaces.Concat(CommandTabs).Concat(DownloadTabs).Concat(ExplorerTabs).Concat(MonitorTabs);

    /// <summary>В каком списке живёт вкладка.</summary>
    public ObservableCollection<Workspace> TabsOf(Workspace workspace) => TabsFor(SectionOf(workspace));

    /// <summary>Вкладки раздела «Серверы» — с вкладками копирования никак не связаны.</summary>
    public ObservableCollection<ServerSet> ServerSets { get; } = new();

    private ServerSet? _activeSet;

    /// <summary>
    /// Набор, который правится на странице «Серверы» (ярлыки наборов наверху). Какой набор
    /// стоит в панели «Целевые сервера», решает каждая вкладка сама — см. <see cref="PaneSet"/>.
    /// </summary>
    public ServerSet ActiveServerSet
    {
        get => _activeSet ?? ServerSets[0];
        set
        {
            if (value is null || ReferenceEquals(_activeSet, value))
            {
                return;
            }

            _activeSet = value;
            RememberInStrip(value);
            Raise();
            RaiseMany(nameof(ServersLeft), nameof(ServersRight));

            foreach (var set in ServerSets)
            {
                set.RaiseActive();
            }

            ActiveServerSetChanged?.Invoke(value);
            SaveServerSets();
        }
    }

    public event Action<ServerSet>? ActiveServerSetChanged;

    /// <summary>Последний открытый набор основной ленты и архива — переживает перезапуск.</summary>
    private ServerSet? _lastMainSet;
    private ServerSet? _lastArchivedSet;

    private void RememberInStrip(ServerSet set)
    {
        if (set.IsArchived)
        {
            _lastArchivedSet = set;
        }
        else
        {
            _lastMainSet = set;
        }
    }

    /// <summary>Набор, открытый в ленте последним, если он ещё там.</summary>
    public ServerSet? LastInStrip(bool archived) =>
        (archived ? _lastArchivedSet : _lastMainSet) is { } set && set.IsArchived == archived && ServerSets.Contains(set) ? set : null;

    // ── две таблицы на странице «Серверы»: выбранная правится кнопками и ярлыками наверху ──

    /// <summary>Набор невыбранной таблицы. Нет своего — первый другой набор.</summary>
    private ServerSet? _otherSet;

    /// <summary>Выбрана правая таблица.</summary>
    private bool _serversRightActive;

    private ServerSet OtherServerSet =>
        _otherSet is { } other && ServerSets.Contains(other)
            ? other
            : ServerSets.FirstOrDefault(s => !ReferenceEquals(s, ActiveServerSet)) ?? ActiveServerSet;

    public ServerSet ServersLeft => _serversRightActive ? OtherServerSet : ActiveServerSet;

    public ServerSet ServersRight => _serversRightActive ? ActiveServerSet : OtherServerSet;

    /// <summary>Какая таблица выбрана: ярлыки наверху и кнопки действуют на неё.</summary>
    public bool ServersRightActive
    {
        get => _serversRightActive;
        set
        {
            if (_serversRightActive == value)
            {
                return;
            }

            // наборы остаются на своих местах — меняется только то, какая таблица выбрана
            var other = OtherServerSet;
            _otherSet = ActiveServerSet;
            _serversRightActive = value;
            _activeSet = null;
            ActiveServerSet = other;
            Raise();
            RaiseMany(nameof(ServersLeft), nameof(ServersRight), nameof(ActiveServerSet));

            foreach (var set in ServerSets)
            {
                set.RaiseActive();
            }

            SaveServerSets();
        }
    }

    /// <summary>
    /// Набор другой таблицы — куда «Перенести» и «Скопировать» отправляют отмеченные. Совпадает с выбранным,
    /// когда обе таблицы показывают один набор.
    /// </summary>
    public ServerSet ServersOther => _serversRightActive ? ServersLeft : ServersRight;

    /// <summary>Серверы сменили набор («Перенести») — таблицы и вкладки перечитывают списки.</summary>
    public void ServersRegrouped()
    {
        foreach (var set in ServerSets)
        {
            set.Sync(Servers);
        }

        foreach (var workspace in AllWorkspaces)
        {
            workspace.SyncServers(Servers);
        }

        SaveServers();
        SaveWorkspaces();
    }

    // ── панель «Целевые сервера»: набор, «Все» и одиночный выбор — у открытой вкладки ──

    /// <summary>
    /// Как было до того, как набор стал своим у каждой вкладки: общий выбор «Все» и общий
    /// одиночный выбор на «Всех». Читаются из файла наборов только для переноса во вкладки.
    /// </summary>
    private bool _legacyAllSets;
    private bool _legacyAllSingleSelect = true;
    private bool _legacyAllSingleSelectCopy;

    /// <summary>Вкладка, чья панель сейчас на экране. Пока вкладки не загружены — нет.</summary>
    /// <remarks>«PowerShell» — режим самой вкладки: её галочки, набор и вид стоят как были, только приглушены.</remarks>
    private Workspace? PaneOwner =>
        _section == AppSection.Servers ? ServersDesk
        : Tabs.Count > 0 ? ActiveWorkspace : null;

    /// <summary>Вкладка, чьи серверы и галочки в панели слева.</summary>
    public Workspace? PaneTab => PaneOwner;

    private Workspace? _serversDesk;

    /// <summary>
    /// Своя скрытая вкладка раздела «Серверы»: проверка связи и строки действий ложатся в её
    /// терминал. Раньше раздел брал открытую вкладку копирования — ответ проверки оказывался
    /// в «Копировании», а замок и галочки панели слева правили ту вкладку.
    /// </summary>
    public Workspace ServersDesk => _serversDesk ??= new Workspace("servers-desk", "Серверы", isMain: false);

    /// <summary>Чей вывод в терминале внизу: на «Серверах» — своей вкладки раздела, иначе открытой.</summary>
    public Workspace TerminalOwner => _section == AppSection.Servers ? ServersDesk : ActiveWorkspace;

    /// <summary>Открытая вкладка «Мониторинга» — даже когда на экране другой раздел.</summary>
    public Workspace ActiveMonitorTab => _activeMonitor ?? MonitorTabs[0];

    /// <summary>Сервер открытой вкладки «Мониторинга» — отмеченный в её панели слева; null — не выбран.</summary>
    public ServerEntry? MonitorServer => MonitorTabs.Count > 0 ? ActiveMonitorTab.MonitorServer : null;

    /// <summary>Период открытой вкладки «Мониторинга».</summary>
    public MonitorRange MonitorRange
    {
        get => MonitorTabs.Count > 0 ? ActiveMonitorTab.MonitorRange : MonitorRange.Live;
        set
        {
            if (MonitorTabs.Count > 0)
            {
                ActiveMonitorTab.MonitorRange = value;
            }
        }
    }

    /// <summary>
    /// Вкладка «Мониторинга», в чей журнал внизу ложатся записи про сервер (связь, сбор истории): та, что
    /// показывает его, — открытая первой; никто не показывает — открытая вкладка раздела.
    /// </summary>
    public Workspace MonitorTabOf(ServerEntry server) =>
        MonitorServer == server ? ActiveMonitorTab : MonitorTabs.FirstOrDefault(t => t.MonitorServer == server) ?? ActiveMonitorTab;

    /// <summary>Набор серверов открытой вкладки — он стоит в панели «Целевые сервера».</summary>
    public ServerSet? PaneSet => PaneOwner?.PaneSet;

    /// <summary>
    /// «Все» у открытой вкладки: в панели серверы всех наборов разом, и копирование с командой
    /// идут на отмеченные из любого набора. Щелчок по набору выключает.
    /// </summary>
    public bool PaneAllSets
    {
        get => PaneOwner?.PaneAllSets ?? false;
        set
        {
            if (PaneOwner is not { } owner || owner.PaneAllSets == value)
            {
                return;
            }

            if (value)
            {
                owner.PickAllSets();
            }
            else if (owner.PaneSet is { } set)
            {
                owner.PickPaneSet(set);
            }

            RaisePane();
            EnforceSingleSelect();
        }
    }

    /// <summary>Щелчок по набору внизу левой панели: открытая вкладка переходит на него.</summary>
    public void PickPaneSet(ServerSet set)
    {
        if (PaneOwner is not { } owner || (!owner.PaneAllSets && ReferenceEquals(owner.PaneSet, set)))
        {
            return;
        }

        owner.PickPaneSet(set);
        RaisePane();
        EnforceSingleSelect();
        AppLog.Hint($"Целевые сервера — из набора «{set.Title}».");
    }

    /// <summary>Подпись под «Целевые сервера»: какой набор у вкладки.</summary>
    public string PaneSetTitle => PaneAllSets ? "Все" : PaneSet?.Title ?? string.Empty;

    /// <summary>Серверы, из которых открытая вкладка выбирает цели: её набора или, на «Всех», все.</summary>
    public IReadOnlyList<ServerEntry> PaneServers =>
        PaneAllSets || PaneSet is not { } set ? Servers.ToList() : set.Servers;

    /// <summary>Сменилась открытая вкладка или её набор — панель слева и переключатель наборов перечитываются.</summary>
    private void RaisePane()
    {
        foreach (var set in ServerSets)
        {
            set.RaiseActive();
        }

        PaneOwner?.RaiseSection();
        RaiseMany(nameof(PaneTab), nameof(PaneSet),nameof(PaneAllSets), nameof(PaneSetTitle), nameof(PaneShowIp), nameof(PaneShowUser), nameof(PaneShowNote), nameof(PaneShowGeo), nameof(CommandLocalPc));
        RaiseTerminalChecks();
        RaiseSingleSelect();
    }

    /// <summary>Вкладка сама сменила набор и свитч (окно копирования в фокусе) — панель слева перечитывается, если она её.</summary>
    public void RefreshPane(Workspace tab)
    {
        if (ReferenceEquals(PaneOwner, tab))
        {
            RaisePane();
        }
    }

    /// <summary>Ряд вкладок — на «Копировании» и на «Команде», у каждой свои вкладки.</summary>
    public bool ShowsWorkspaceTabs =>
        _section is AppSection.Files or AppSection.Command or AppSection.Download or AppSection.Explorer or AppSection.Monitor;

    /// <summary>Ряд наборов серверов виден только на «Серверах».</summary>
    public bool ShowsServerSetTabs => _section == AppSection.Servers;

    /// <summary>Переключатель «Одиночный выбор» под серверами — на «Команде» и на «Копировании».</summary>
    public bool ShowsSingleSelectSwitch => _section is AppSection.Command or AppSection.Files or AppSection.Download;

    /// <summary>Переключатель «Одиночный выбор»: свой у каждой вкладки.</summary>
    public bool SingleSelectHere
    {
        get => PaneOwner?.IsPaneSingleSelect ?? false;
        set
        {
            if (PaneOwner is not { } owner || !ShowsSingleSelectSwitch || owner.SingleSelect == value)
            {
                return;
            }

            // вкладка сама оставляет один сервер или возвращает прежние отметки
            owner.SetSingleSelect(value);
            RaiseSingleSelect();

            AppLog.Hint(value
                ? "Одиночный выбор включён."
                : "Одиночный выбор выключен — можно отмечать несколько серверов.");
        }
    }

    /// <summary>Галочки панели работают как кружки: у открытой вкладки включён одиночный выбор.</summary>
    public bool PaneSingleSelect => SingleSelectHere;

    /// <summary>«Отметить все» в одиночном выборе смысла не имеет — кнопку прячем.</summary>
    public bool ShowsToggleAllServers => !PaneSingleSelect;

    /// <summary>«PowerShell» под «Наборы серверов» — только на «Команде».</summary>
    public bool ShowsLocalPc => _section == AppSection.Command;

    /// <summary>«Команда»: открытая вкладка в режиме «PowerShell» — её команды идут на этот компьютер.</summary>
    /// <remarks>Запись — свитч рядом с «PowerShell»: включает режим у открытой вкладки или возвращает её к серверам.</remarks>
    public bool CommandLocalPc
    {
        get => _section == AppSection.Command && ActiveWorkspace.LocalPc;
        set => SwitchLocalPc(value);
    }

    /// <summary>
    /// Режим «PowerShell» у открытой вкладки «Команды»: включается и выключается на ней самой и помнится за ней.
    /// Пока команда вкладки идёт, режим не меняется — иначе её вывод и ответы ушли бы не туда.
    /// </summary>
    public void SwitchLocalPc(bool on)
    {
        if (_section != AppSection.Command || CommandLocalPc == on)
        {
            return;
        }

        var tab = ActiveWorkspace;

        if (tab.CommandBatch.IsRunning)
        {
            AppLog.Hint("Команда вкладки ещё выполняется — дождитесь конца или остановите её, потом меняйте режим.", LogLevel.Warning);

            // свитч уже перещёлкнулся — вернуть его, когда привязка закончит запись
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => Raise(nameof(CommandLocalPc))));
            return;
        }

        tab.SetLocalPc(on);
        RaisePane();
        SaveWorkspaces();
        AppLog.Hint(on
            ? $"Вкладка «{tab.Title}»: команды выполняются в PowerShell на этом компьютере. Серверы выбираются после выключения режима."
            : $"Вкладка «{tab.Title}»: команды снова выполняются на серверах.");
    }

    private void RaiseSingleSelect() => RaiseMany(
        nameof(ShowsLocalPc),
        nameof(ShowsSingleSelectSwitch),
        nameof(SingleSelectHere),
        nameof(PaneSingleSelect),
        nameof(ShowsToggleAllServers));

    /// <summary>В одиночном выборе отмечено несколько — оставляем первый, остальные снимаем.</summary>
    private void EnforceSingleSelect()
    {
        // одиночный выбор свой у каждой вкладки — и действует в её разделе
        foreach (var workspace in Tabs)
        {
            if (workspace.IsPaneSingleSelect)
            {
                workspace.KeepOneServer();
            }
        }
    }

    /// <summary>Строка вкладок наверху: в «Настройках» её нет.</summary>
    public bool ShowsTabStrip => ShowsWorkspaceTabs || ShowsServerSetTabs;

    /// <summary>Наборы в боковой панели под серверами — когда есть из чего выбирать.</summary>
    public bool ShowsSetSwitcher => ServerSets.Count > 1;

    public AppSettings Settings { get; private set; } = new();

    private const int MaxOutputLife = 99 * 60;

    /// <summary>Срок жизни вывода в терминале: общий для всех вкладок, кнопками у терминала.</summary>
    public TimeSpan OutputLife => TimeSpan.FromSeconds(Math.Clamp(Settings.OutputLifeSeconds, 0, MaxOutputLife));

    /// <summary>
    /// «−» и «+» у срока: по 30 секунд, а у нуля мельче — ниже 30 секунд по 10, ниже 10 по 5,
    /// ниже 5 по одной. Вверх — те же ступени обратно; потолок — 99 минут.
    /// </summary>
    public void StepOutputLife(int direction)
    {
        var s = (int)OutputLife.TotalSeconds;

        s = direction > 0
            ? s + (s < 5 ? 1 : s < 10 ? 5 : s < 30 ? 10 : 30)
            : s - (s <= 5 ? 1 : s <= 10 ? 5 : s <= 30 ? 10 : 30);

        s = Math.Clamp(s, 0, MaxOutputLife);

        if (Settings.OutputLifeSeconds == s)
        {
            return;
        }

        Settings.OutputLifeSeconds = s;
        SaveSettings();
        TickOutputLife();
    }

    /// <summary>Раз в секунду: окошки срока отсчитывают, у кого вышло — терминал вкладки очищается.</summary>
    public void TickOutputLife()
    {
        foreach (var workspace in AllWorkspaces)
        {
            workspace.TickOutputLife();
        }
    }

    /// <summary>Шрифт вывода — общий у панели под выводом и отдельного окна.</summary>
    public double OutputFontSize => Math.Clamp(Settings.OutputFontSize, MinOutputFont, MaxOutputFont);

    private const double MinOutputFont = 9;
    private const double MaxOutputFont = 28;

    /// <summary>Лупа: шрифт вывода на <paramref name="step"/> точек крупнее (минус — мельче).</summary>
    public void ZoomOutput(double step)
    {
        var size = Math.Clamp(OutputFontSize + step, MinOutputFont, MaxOutputFont);

        if (size == Settings.OutputFontSize)
        {
            return;
        }

        Settings.OutputFontSize = size;
        Raise(nameof(OutputFontSize));
        SaveSettings();
    }

    /// <summary>
    /// Галочка «IP» под панелью серверов: под каждым сервером — его адрес.
    /// Своя у каждой вкладки «Копирования» и «Команды»; на «Серверах» — у открытой вкладки копирования.
    /// </summary>
    public bool PaneShowIp
    {
        get => PaneOwner?.PaneShowIp ?? false;
        set
        {
            if (PaneOwner is not { } owner || owner.PaneShowIp == value)
            {
                return;
            }

            owner.SetShowIp(value);
            Raise();
            AppLog.Hint(value ? "Под целевыми серверами показывается адрес." : "Адрес под целевыми серверами скрыт.");
        }
    }

    /// <summary>Галочка «User» под панелью серверов: под каждым сервером — имя пользователя. Своя у вкладки.</summary>
    public bool PaneShowUser
    {
        get => PaneOwner?.PaneShowUser ?? false;
        set
        {
            if (PaneOwner is not { } owner || owner.PaneShowUser == value)
            {
                return;
            }

            owner.SetShowUser(value);
            Raise();
            AppLog.Hint(value ? "Под целевыми серверами показывается имя пользователя." : "Имя пользователя под целевыми серверами скрыто.");
        }
    }

    /// <summary>Кнопка «Note» в шапке панели серверов: под каждым сервером — его заметка. Своя у вкладки.</summary>
    public bool PaneShowNote
    {
        get => PaneOwner?.PaneShowNote ?? false;
        set
        {
            if (PaneOwner is not { } owner || owner.PaneShowNote == value)
            {
                return;
            }

            owner.SetShowNote(value);
            Raise();
            AppLog.Hint(value ? "Под целевыми серверами показываются заметки." : "Заметки под целевыми серверами скрыты.");
        }
    }

    /// <summary>Кнопка «Geo» в шапке панели серверов: под каждым сервером — страна и город. Своя у вкладки.</summary>
    public bool PaneShowGeo
    {
        get => PaneOwner?.PaneShowGeo ?? false;
        set
        {
            if (PaneOwner is not { } owner || owner.PaneShowGeo == value)
            {
                return;
            }

            owner.SetShowGeo(value);
            Raise();
            AppLog.Hint(value ? "Под целевыми серверами показываются страна и город." : "Страна и город под целевыми серверами скрыты.");
        }
    }

    // ── «авто», «*.txt» и CopyPass в строке терминала — свои у вкладки ─────────
    //
    // Записи по разделам (…BySection) остались от версий, где галочки были у раздела:
    // читаются один раз, когда вкладка из такого файла получает галочки своего раздела.

    /// <summary>У раздела до 3.0.9 были «авто» копирования, а не команд — запасное значение.</summary>
    private static bool UsesCopyingAutos(AppSection section) =>
        section is AppSection.Files or AppSection.Download or AppSection.Explorer;

    /// <summary>«Авто» у «Все логи» раздела, как сохранена. Без своей записи — общая прежних версий.</summary>
    public bool StoredAutoCopyAll(AppSection section) =>
        Settings.AutoCopyAllBySection.TryGetValue(section.ToString(), out var on) ? on
        : UsesCopyingAutos(section) ? Settings.AutoCopyAllAfterCopy : Settings.AutoCopyAll;

    /// <summary>«Авто» у «Текущий лог» раздела, как сохранена.</summary>
    public bool StoredAutoCopyCurrent(AppSection section) =>
        Settings.AutoCopyCurrentBySection.TryGetValue(section.ToString(), out var on) ? on
        : UsesCopyingAutos(section) ? Settings.AutoCopyCurrentAfterCopy : Settings.AutoCopyCurrent;

    /// <summary>
    /// «Авто» раздела: по окончании вывод запуска сам уходит в буфер. Галочка одна на обе кнопки —
    /// раньше их было две, и включённая любая из них считается включённой.
    /// </summary>
    public bool StoredAutoCopy(AppSection section) => StoredAutoCopyAll(section) || StoredAutoCopyCurrent(section);

    /// <summary>
    /// Галочка «авто» в строке терминала — у каждой вкладки своя, одна на «Все логи» и «Текущий лог»:
    /// по окончании копируется вывод всех серверов запуска (при одном сервере — он же текущий).
    /// </summary>
    public bool AutoCopyCurrent
    {
        get => PaneOwner?.AutoCopy ?? false;
        set
        {
            if (PaneOwner is not { } owner || !owner.SetAutoCopy(value))
            {
                return;
            }

            // сняли «авто» вкладки — её CopyPass вставлять нечего, снимается и она, и разовая
            var once = !value && owner.CopyPassOnce;

            if (once)
            {
                owner.CopyPassOnce = false;
            }

            if (!value && (owner.SetCopyPass(false) || once))
            {
                Services.CopyPass.Disarm();
            }

            RaiseTerminalChecks();
        }
    }

    /// <summary>
    /// Галочка «Auto Copy»: только автокопия, без вставки. С «Auto Copy &amp; Paste» они исключают друг друга —
    /// поставили эту, та снимается. Внутри вставка — та же автокопия плюс CopyPass.
    /// </summary>
    public bool AutoCopyOnly
    {
        get => AutoCopyCurrent && !CopyPass;
        set
        {
            if (PaneOwner is not { } owner)
            {
                return;
            }

            if (value)
            {
                var hadPaste = owner.CopyPass || owner.CopyPassOnce;
                owner.CopyPassOnce = false;
                owner.SetCopyPass(false);

                if (hadPaste)
                {
                    Services.CopyPass.Disarm();
                }

                owner.SetAutoCopy(true);
                RaiseTerminalChecks();
            }
            else
            {
                AutoCopyCurrent = false;
            }
        }
    }

    /// <summary>Галочки строки терминала — у открытой вкладки: сменилась вкладка или раздел, они перечитываются.</summary>
    private void RaiseTerminalChecks() =>
        RaiseMany(nameof(AutoCopyCurrent), nameof(AutoCopyOnly), nameof(CopyPass), nameof(CopyPassOnceOn), nameof(CopyPassAvailable), nameof(LogAsFile));

    /// <summary>CopyPass работает вместе с «Auto Copy»: без неё галочка гаснет. «Буфер .txt» от неё не зависит.</summary>
    public bool CopyPassAvailable => AutoCopyCurrent;

    /// <summary>Вкладка, чья операция: её галочки решают, что делать с выводом по окончании.</summary>
    public Workspace TabOfBatch(OperationBatch batch) => OwnerOf(batch) ?? ActiveWorkspace;

    /// <summary>«*.txt» раздела из файла прежних версий — только для переноса во вкладки.</summary>
    private bool LegacyLogAsFile(AppSection section) =>
        Settings.LogAsFileBySection.TryGetValue(section.ToString(), out var on) && on;

    /// <summary>Галочка «Буфер .txt» в строке терминала — у каждой вкладки своя; кнопкам копирования она нужна и без «Auto Copy».</summary>
    public bool LogAsFile
    {
        get => PaneOwner is { } owner && owner.LogAsFile;
        set
        {
            if (PaneOwner is not { } owner || !owner.SetLogAsFile(value))
            {
                return;
            }

            Raise();
        }
    }

    /// <summary>
    /// Свитч «Везде» рядом с «Выполнить»: включён — запуск идёт на всех вкладках раздела сразу,
    /// после вопроса. «Сравнить» тоже идёт на всех, но без вопроса — оно ничего не меняет. Свой у раздела.
    /// </summary>
    public bool Everywhere
    {
        get => Settings.EverywhereBySection.TryGetValue(_section.ToString(), out var on) && on;
        set
        {
            if (Everywhere == value)
            {
                return;
            }

            Settings.EverywhereBySection[_section.ToString()] = value;
            Raise();
            SaveSettings();
            AppLog.Hint(EverywhereHint(_section, value));
        }
    }

    /// <summary>Пояснение к свитчу «Везде»: что теперь делают кнопки раздела.</summary>
    private static string EverywhereHint(AppSection section, bool on)
    {
        var run = section switch
        {
            AppSection.Files => "скопирует",
            AppSection.Download => "скачает",
            _ => "запустит команды",
        };
        var compare = section is AppSection.Files or AppSection.Download;

        return on
            ? $"Везде включено: «Выполнить» {run} во всех вкладках раздела, спросив перед запуском"
              + (compare ? ", а «Сравнить» сверит все вкладки." : ".")
            : compare
                ? "Везде выключено: «Выполнить» и «Сравнить» работают только в открытой вкладке."
                : "Везде выключено: «Выполнить» работает только в открытой вкладке.";
    }

    /// <summary>Куда писать разовые действия раздела; нет своей записи — всё включено.</summary>
    public ActionOutputPrefs ActionOutputOf(AppSection section) =>
        Settings.ActionOutputBySection.TryGetValue(section.ToString(), out var prefs) ? prefs : new ActionOutputPrefs();

    /// <summary>Шестерёнка поменяла галочку раздела — запись появляется у раздела и сохраняется.</summary>
    public void SetActionOutput(AppSection section, Action<ActionOutputPrefs> change)
    {
        var key = section.ToString();

        if (!Settings.ActionOutputBySection.TryGetValue(key, out var prefs))
        {
            prefs = new ActionOutputPrefs();
            Settings.ActionOutputBySection[key] = prefs;
        }

        change(prefs);
        SaveSettings();
    }

    /// <summary>
    /// CopyPass есть только там, где жмут «Выполнить»: «Команда», «Копирование», «Скачивание».
    /// В «Проводнике» и на «Серверах» её нет — там нечего отправлять в чат.
    /// </summary>
    public static bool OffersCopyPass(AppSection section) =>
        section is AppSection.Command or AppSection.Files or AppSection.Download;

    public System.Windows.Visibility CopyPassVisibility =>
        OffersCopyPass(_section) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>CopyPass раздела из файла прежних версий — только для переноса во вкладки.</summary>
    private bool LegacyCopyPass(AppSection section) =>
        OffersCopyPass(section) && (Settings.CopyPassBySection.TryGetValue(section.ToString(), out var on) ? on : Settings.CopyPass);

    /// <summary>CopyPass вкладки, как сохранена: в разделе без CopyPass её нет.</summary>
    public bool CopyPassOf(Workspace tab) => OffersCopyPass(SectionOf(tab)) && (tab.CopyPass || tab.CopyPassOnce);

    /// <summary>CopyPass открытой вкладки стоит на один раз — в квадратике «1» вместо галочки.</summary>
    public bool CopyPassOnceOn => CopyPass && PaneOwner is { CopyPassOnce: true };

    /// <summary>Правый щелчок по CopyPass: включить на одну автокопию, повторный — снять. Вставке нужна автокопия — включается сама.</summary>
    public void ToggleCopyPassOnce()
    {
        if (PaneOwner is not { } owner)
        {
            return;
        }

        owner.SetAutoCopy(true);

        if (owner.CopyPassOnce)
        {
            owner.CopyPassOnce = false;
            Services.CopyPass.Disarm();
        }
        else
        {
            owner.SetCopyPass(false);
            owner.CopyPassOnce = true;
        }

        RaiseTerminalChecks();
    }

    /// <summary>Автокопия взвела вставку — разовая CopyPass вкладки израсходована.</summary>
    public void UseCopyPassOnce(Workspace tab)
    {
        if (!tab.CopyPassOnce)
        {
            return;
        }

        tab.CopyPassOnce = false;
        RaiseMany(nameof(CopyPass), nameof(CopyPassOnceOn), nameof(AutoCopyOnly));
    }

    /// <summary>
    /// Вкладка из файла прежней версии, где «авто», «*.txt» и CopyPass были у раздела:
    /// она получает галочки своего раздела — после обновления всё работает как раньше.
    /// </summary>
    private void InitLegacyTerminalChecks(Workspace tab, WorkspaceState state, AppSection section)
    {
        if (state.AutoCopy is null)
        {
            tab.InitTerminalChecks(StoredAutoCopy(section), LegacyLogAsFile(section), LegacyCopyPass(section));
        }
    }

    /// <summary>
    /// Галочка «Auto Copy &amp; Paste» в строке терминала — у каждой вкладки своя. Независима от «Auto Copy», но
    /// исключает её: поставили — автокопия включается сама (вставлять без неё нечего), «Auto Copy» снимается;
    /// сняли — выключено всё.
    /// </summary>
    public bool CopyPass
    {
        get => PaneOwner is { } owner && CopyPassOf(owner) && CopyPassAvailable;
        set
        {
            if (PaneOwner is not { } owner)
            {
                return;
            }

            // поставили — вставке нужна автокопия; сняли — гаснет и она: ни той, ни другой
            owner.SetAutoCopy(value);

            // левый щелчок по разовой: она снимается, постоянная не включается
            var once = owner.CopyPassOnce;
            owner.CopyPassOnce = false;

            if (!owner.SetCopyPass(value && !once) && !once)
            {
                RaiseTerminalChecks();
                return;
            }

            Raise(nameof(CopyPassOnceOn));

            // сняли — ждущий лог не вставится
            if (!value)
            {
                Services.CopyPass.Disarm();
            }

            RaiseTerminalChecks();
        }
    }

    /// <summary>
    /// «Сохранять вывод» у окна вывода: в нём весь вывод выбранного сервера по всем строкам журнала подряд —
    /// например, вся сессия «PowerShell» со всеми ответами. Снято — только выбранная строка.
    /// </summary>
    public bool OutputWhole
    {
        get => Settings.OutputWhole;
        set
        {
            if (Settings.OutputWhole == value)
            {
                return;
            }

            Settings.OutputWhole = value;
            Raise();
            SaveSettings();
        }
    }

    /// <summary>
    /// Склеивать вывод копирования с выводом команд после копирования (была галочка «+ команды»). Убрано
    /// 23.11: команды после копирования и так стоят своими строками в терминале и копируются его кнопками.
    /// </summary>
    public bool CopyWithChain => false;

    /// <summary>
    /// Отмеченные серверы в панели слева выделены рамкой и фоном — там, где по ним что-то запускается:
    /// «Копирование», «Команда», «Скачивание». На «Серверах» галочки слева значат другое.
    /// </summary>
    public bool PaneHighlightsPicks => _section is AppSection.Files or AppSection.Command or AppSection.Download or AppSection.Monitor;

    /// <summary>Значок «окно команды» в строке кнопок терминала — только в «Проводнике»: на других страницах окно команды своё.</summary>
    public System.Windows.Visibility CommandFlipVisibility =>
        _section == AppSection.Explorer ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>
    /// Личные команды строки копирования — для поля вывода, которое показывает их следом:
    /// галочка «+ команды» стоит и у вкладки включены команды после копирования. Иначе null.
    /// </summary>
    /// <summary>
    /// Строка команд после копирования, что шла следом за этой строкой копирования. Прогоны
    /// копятся, у сервера строк бывает несколько: подходит строка команд того же сервера,
    /// появившаяся после этой строки и раньше следующей строки копирования этого сервера.
    /// </summary>
    public static OperationResult? AfterRowOf(OperationBatch copy, OperationResult row, OperationBatch chain)
    {
        var next = copy.Results
            .Where(r => ReferenceEquals(r.Server, row.Server) && r.Created > row.Created)
            .Select(r => (DateTime?)r.Created)
            .Min();

        return chain.Results.LastOrDefault(c => ReferenceEquals(c.Server, row.Server)
            && c.Created >= row.Created
            && (next is null || c.Created < next));
    }

    /// <summary>То же по одной строке копирования: её вкладка и команды после копирования находятся сами.</summary>
    public OperationResult? AfterRowOf(OperationResult copyRow) =>
        ChainBatchOf(copyRow) is { } chain
        && Workspaces.FirstOrDefault(w => w.CopyBatch.Results.Contains(copyRow)) is { } owner
            ? AfterRowOf(owner.CopyBatch, copyRow, chain)
            : null;

    public OperationBatch? ChainBatchOf(OperationResult copyRow)
    {
        if (!CopyWithChain)
        {
            return null;
        }

        var owner = Workspaces.FirstOrDefault(w => w.CopyBatch.Results.Contains(copyRow));
        return owner is { ShowsChain: true, Personal: { } personal } ? personal.CommandBatch : null;
    }

    /// <summary>
    /// Команды после копирования этой вкладки — их строки встают в таблице терминала под строками
    /// копирования. Null — у вкладки их нет или они выключены.
    /// </summary>
    public OperationBatch? AfterCopyBatchOf(OperationBatch copy)
    {
        var owner = Workspaces.FirstOrDefault(w => ReferenceEquals(w.CopyBatch, copy));
        return owner is { ShowsChain: true, Personal: { } personal } ? personal.CommandBatch : null;
    }

    /// <summary>
    /// Вывод личных команд к выводу копирования — если галочка «+ команды» стоит, у вкладки
    /// включены команды после копирования и они уже что-то вывели. Иначе null.
    /// </summary>
    public OperationBatch? ChainFor(OperationBatch copy)
    {
        // у сравнения личные команды не идут — их прошлый вывод к его отчёту не клеится
        if (!CopyWithChain || copy.OperationName.StartsWith(Workspace.CompareName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // личные команды или разовая из мини-терминала; вывод прошлых запусков, что были до этого
        // копирования (команды не пошли), к его отчёту не клеится
        var owner = Workspaces.FirstOrDefault(w => ReferenceEquals(w.CopyBatch, copy));
        return owner?.ReportChain is { HasResults: true } chain
            && !(chain.StartedAt is { } ran && copy.StartedAt is { } copied && ran < copied)
                ? chain
                : null;
    }

    /// <summary>Команда или копирование (или повтор упавших) закончились на всех серверах — пора забрать вывод.</summary>
    public event Action<OperationBatch>? OperationFinished;

    public void NotifyFinished(OperationBatch batch) => OperationFinished?.Invoke(batch);

    /// <summary>Ответ в сессию «PowerShell» отработал: сессия снова ждёт ввода. Для «авто» — как конец команды.</summary>
    public event Action<OperationResult>? TurnFinished;

    public void NotifyTurnFinished(OperationResult turn) => TurnFinished?.Invoke(turn);

    /// <summary>Действие легло строкой в журнал вкладки с «авто» — его вывод пора в буфер.</summary>
    public event Action<Workspace, OperationResult>? ActionAdded;

    public void NotifyActionAdded(Workspace tab, OperationResult row) => ActionAdded?.Invoke(tab, row);

    /// <summary>Это вывод команды — одной вкладки или сводка «Выполнить везде», а не копирования или проверки связи.</summary>
    public bool IsCommandBatch(OperationBatch batch) =>
        AllWorkspaces.Any(w => ReferenceEquals(w.CommandBatch, batch))
        || CommandTabs.Any(w => ReferenceEquals(w.SummaryBatch, batch));

    /// <summary>Это вывод копирования — одной вкладки или сводка «Выполнить везде».</summary>
    public bool IsCopyBatch(OperationBatch batch) =>
        Workspaces.Concat(DownloadTabs).Concat(ExplorerTabs)
            .Any(w => ReferenceEquals(w.CopyBatch, batch) || ReferenceEquals(w.SummaryBatch, batch));

    /// <summary>Вкладка, чья это операция.</summary>
    public Workspace? OwnerOf(OperationBatch batch) => AllWorkspaces.FirstOrDefault(w =>
        ReferenceEquals(w.CommandBatch, batch)
        || ReferenceEquals(w.CopyBatch, batch)
        || ReferenceEquals(w.SummaryBatch, batch)
        || ReferenceEquals(w.CheckBatch, batch))
        ?? (_serversDesk is { } desk && (ReferenceEquals(desk.CheckBatch, batch) || ReferenceEquals(desk.CopyBatch, batch)
            || ReferenceEquals(desk.CommandBatch, batch) || ReferenceEquals(desk.SummaryBatch, batch)) ? desk : null);

    /// <summary>
    /// Вкладка, которую пользователь видит сейчас: на «Команде» — открытая командная,
    /// в остальных разделах — открытая вкладка копирования.
    /// </summary>
    public Workspace ActiveWorkspace
    {
        get => TabSection switch
        {
            AppSection.Command => _activeCommand ?? CommandTabs[0],
            AppSection.Download => _activeDownload ?? DownloadTabs[0],
            AppSection.Explorer => _activeExplorer ?? ExplorerTabs[0],
            AppSection.Monitor => _activeMonitor ?? MonitorTabs[0],
            _ => _active ?? Workspaces[0],
        };
        set
        {
            if (value is null || ReferenceEquals(value, _serversDesk))
            {
                return;
            }

            var section = SectionOf(value);
            var current = section switch
            {
                AppSection.Command => _activeCommand,
                AppSection.Download => _activeDownload,
                AppSection.Explorer => _activeExplorer,
                AppSection.Monitor => _activeMonitor,
                _ => _active,
            };

            if (ReferenceEquals(current, value))
            {
                return;
            }

            switch (section)
            {
                case AppSection.Command:
                    _activeCommand = value;

                    // выбрал в «Командах» другую вкладку сам — она и запоминается
                    if (!ReferenceEquals(value, _jumpedTo))
                    {
                        _commandBeforeJump = null;
                        _jumpedTo = null;
                    }

                    break;
                case AppSection.Download:
                    _activeDownload = value;
                    break;
                case AppSection.Explorer:
                    _activeExplorer = value;

                    // ушли из вкладки-фильтра на другую вкладку «Проводника» — фильтр закрывается
                    if (_filterTab is { } filter && !ReferenceEquals(value, filter))
                    {
                        Left(filter);
                        _filterTab = null;
                        _explorerBeforeFilter = null;
                        ExplorerTabs.Remove(filter);
                    }

                    break;
                case AppSection.Monitor:
                    _activeMonitor = value;
                    break;
                default:
                    _active = value;
                    break;
            }

            RememberInStrip(value);

            // вкладка другого раздела стала текущей «за кадром» — на экране ничего не меняется
            if (section != TabSection)
            {
                SaveWorkspaces();
                return;
            }

            Raise();
            Raise(nameof(TerminalOwner));

            // статус на ярлыке нужен, чтобы не бегать по вкладкам: зашли — он уже не нужен.
            // Метку идущей операции не трогаем: она гаснет сама по её окончании.
            if (value.Status != WorkspaceStatus.Running)
            {
                value.ClearStatus();
            }

            RaiseDim();

            // у вкладки свой набор и свой одиночный выбор — панель слева переключается на них
            RaisePane();
            ActiveWorkspaceChanged?.Invoke(value);
            SaveWorkspaces();
        }
    }

    /// <summary>
    /// Открытый раздел. Ярлыки вкладок пишут статистику по нему: на копировании — файлы,
    /// на команде — размер команды, и всегда число отмеченных серверов.
    /// </summary>
    public AppSection Section
    {
        get => _section;
        set
        {
            if (_section == value)
            {
                return;
            }

            var before = TabsLoaded ? ActiveWorkspace : null;

            var leaving = _section;
            _section = value;

            if (leaving == AppSection.Command && value != AppSection.Command)
            {
                ReturnFromJump();
            }

            if (leaving == AppSection.Explorer && value != AppSection.Explorer)
            {
                CloseExplorerFilter();
            }

            // лента показывает вкладки открытого раздела — сначала список, потом выбор в нём
            RaiseMany(nameof(Section), nameof(Tabs), nameof(ShowsWorkspaceTabs), nameof(ShowsServerSetTabs), nameof(ShowsTabStrip),
                nameof(AutoCopyCurrent), nameof(AutoCopyOnly), nameof(CopyPass), nameof(CopyPassAvailable), nameof(CopyPassVisibility), nameof(LogAsFile), nameof(CommandFlipVisibility), nameof(PaneHighlightsPicks),
                nameof(Everywhere), nameof(TerminalOwner),
                nameof(PaneShowIp), nameof(PaneShowUser), nameof(PaneShowNote), nameof(PaneShowGeo));
            RaisePane();
            EnforceSingleSelect();

            // у копирования и команды свои наборы отмеченных серверов: смена раздела
            // перепривязывает панель слева на нужный набор
            foreach (var workspace in AllWorkspaces)
            {
                workspace.RaiseTabCounts();
                workspace.RaiseSection();
            }

            // у «Команды» и «Копирования» своя открытая вкладка: при переходе между ними
            // текущей становится та, на которой человек был в этом разделе в прошлый раз
            if (before is not null && !ReferenceEquals(before, ActiveWorkspace))
            {
                var now = ActiveWorkspace;

                // зашли на вкладку — итог на её ярлыке увиден
                if (now.Status != WorkspaceStatus.Running)
                {
                    now.ClearStatus();
                }

                RaiseMany(nameof(ActiveWorkspace), nameof(PaneTab));
                RaiseDim();
                ActiveWorkspaceChanged?.Invoke(now);
            }
        }
    }

    public event Action<Workspace>? ActiveWorkspaceChanged;

    /// <summary>Последняя открытая вкладка основной ленты и архива — в каждом разделе своя, переживает перезапуск.</summary>
    private readonly Dictionary<(ObservableCollection<Workspace> Tabs, bool Archived), Workspace> _lastInStrip = [];

    /// <summary>Вкладку открыли — она последняя в своей ленте. Личной и вкладки-фильтра в лентах нет.</summary>
    public void RememberInStrip(Workspace workspace)
    {
        if (!workspace.IsPersonal && workspace.FilterOf is null && !ReferenceEquals(workspace, _serversDesk))
        {
            _lastInStrip[(TabsOf(workspace), workspace.IsArchived)] = workspace;
        }
    }

    /// <summary>Вкладка, открытая в ленте последней, если она ещё там.</summary>
    public Workspace? LastInStrip(ObservableCollection<Workspace> tabs, bool archived) =>
        _lastInStrip.GetValueOrDefault((tabs, archived)) is { } last && last.IsArchived == archived && tabs.Contains(last) ? last : null;

    /// <summary>Просьба показать терминал внизу окна — операция только что запущена.</summary>
    public event Action? TerminalRequested;

    public void RequestTerminal() => TerminalRequested?.Invoke();

    private void RaiseDim()
    {
        foreach (var workspace in AllWorkspaces)
        {
            workspace.RaiseDim();
        }
    }

    /// <summary>Первая вкладка открытого раздела.</summary>
    public Workspace MainWorkspace => Tabs.FirstOrDefault(w => w.IsMain) ?? Tabs[0];

    /// <summary>Отмеченные серверы текущей вкладки.</summary>
    public IReadOnlyList<ServerEntry> SelectedServers => ActiveWorkspace.SelectedServers;

    public void Load()
    {
        Settings = ReadJson<AppSettings>(AppPaths.SettingsFile) ?? new AppSettings();

        var servers = ReadJson<List<ServerEntry>>(AppPaths.ServersFile) ?? new List<ServerEntry>();

        Servers.Clear();
        foreach (var s in servers)
        {
            Track(s);
            Servers.Add(s);
        }

        AppLog.Debug($"Загружено серверов: {Servers.Count}");

        LoadServerSets();
        ServerSets.CollectionChanged += (_, _) =>
        {
            RaiseMany(nameof(ShowsSetSwitcher), nameof(ServersLeft), nameof(ServersRight));
            RaiseSetsCanClose();
        };
        Servers.CollectionChanged += OnServersChanged;

        LoadWorkspaces();

        if (_paneMigrated)
        {
            SaveWorkspaces();
        }
    }

    // ── наборы серверов ────────────────────────────────────────────────────────

    /// <param name="how">Чем добавили — в журнал («кнопкой «+»», «Ctrl+T»…): иначе не понять, откуда взялся.</param>
    public ServerSet AddServerSet(bool archived = false, string? how = null)
    {
        var set = new ServerSet(Guid.NewGuid().ToString("N"), NextSetTitle()) { IsArchived = archived };

        // новый набор пустой: серверы в него добавляются руками
        ServerSets.Add(set);
        SaveServerSets();

        ActionLog.Info($"Добавлен набор серверов «{set.Title}»{How(how)} · всего наборов {ServerSets.Count}", null, AppSection.Servers);
        return set;
    }

    /// <summary>
    /// Закрывает набор вместе с его серверами. Подтверждение спрашивает вызывающий:
    /// серверы удаляются насовсем, вернуть их нечем.
    /// </summary>
    public bool RemoveServerSet(ServerSet set)
    {
        if (!set.CanClose)
        {
            AppLog.Hint("Последний набор в ленте закрыть нельзя.", LogLevel.Warning);
            return false;
        }

        if (AllWorkspaces.Any(w => w.IsBusy))
        {
            AppLog.Hint("Идёт операция — дождитесь её окончания, потом закрывайте набор.", LogLevel.Warning);
            return false;
        }

        var index = ServerSets.IndexOf(set);

        if (index < 0)
        {
            return false;
        }

        var doomed = set.Servers;

        // сначала уходит вкладка, чтобы удаление серверов не гоняло её пересчёт
        ServerSets.Remove(set);

        if (ReferenceEquals(_activeSet, set))
        {
            ActiveServerSet = NeighborSet(index, set.IsArchived);
        }

        // имена — до удаления: после него у набора серверов уже нет
        var gone = doomed.Select(s => s.Display).ToList();

        foreach (var server in doomed)
        {
            Servers.Remove(server);
        }

        SaveServers();
        SaveServerSets();

        // вкладки, у которых был этот набор, переходят на первый
        RaisePane();

        ActionLog.Warn($"Набор серверов «{set.Title}» закрыт, удалено серверов: {gone.Count}", null, AppSection.Servers, null, gone);
        return true;
    }

    public void SaveServerSets()
    {
        if (_loading || ServerSets.Count == 0)
        {
            return;
        }

        UndoJournal.Touch();

        WriteJson(AppPaths.ServerSetsFile, new ServerSetsFile
        {
            ActiveId = ActiveServerSet.Id,
            OtherId = OtherServerSet.Id,
            RightActive = _serversRightActive,
            LastMainId = LastInStrip(archived: false)?.Id,
            LastArchivedId = LastInStrip(archived: true)?.Id,
            Sets =ServerSets.Select(s => s.ToState()).ToList(),
        });
    }

    private void LoadServerSets()
    {
        _loading = true;

        try
        {
            var file = ReadJson<ServerSetsFile>(AppPaths.ServerSetsFile);
            var states = file?.Sets ?? new List<ServerSetState>();

            // до наборов серверы жили одним списком — он и становится первым набором
            if (states.Count == 0)
            {
                states.Add(new ServerSetState { Id = Guid.NewGuid().ToString("N"), Title = "Основной" });
            }

            for (var i = 0; i < states.Count; i++)
            {
                var state = states[i];
                var set = new ServerSet(
                    string.IsNullOrWhiteSpace(state.Id) ? Guid.NewGuid().ToString("N") : state.Id,
                    string.IsNullOrWhiteSpace(state.Title) ? (i == 0 ? "Основной" : $"Набор {i + 1}") : state.Title);

                set.RestoreSingleSelect(state.SingleSelect ?? true, state.SingleSelectCopy);
                set.IsArchived = state.Archived;
                ServerSets.Add(set);
            }

            // в основной ленте всегда есть хоть один набор
            if (ServerSets.All(s => s.IsArchived))
            {
                ServerSets[0].IsArchived = false;
            }

            // сервер без набора или из пропавшего набора не теряем — он уходит в первый
            var known = ServerSets.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var adopted = 0;

            foreach (var server in Servers.Where(s => !known.Contains(s.SetId)))
            {
                server.SetId = ServerSets[0].Id;
                adopted++;
            }

            foreach (var set in ServerSets)
            {
                set.Sync(Servers);
            }

            _activeSet = ServerSets.FirstOrDefault(s => s.Id == file?.ActiveId) ?? ServerSets[0];
            _lastMainSet = ServerSets.FirstOrDefault(s => s.Id == file?.LastMainId);
            _lastArchivedSet = ServerSets.FirstOrDefault(s => s.Id == file?.LastArchivedId);
            RememberInStrip(_activeSet);
            _otherSet = ServerSets.FirstOrDefault(s => s.Id == file?.OtherId);
            _serversRightActive = file?.RightActive == true;
            _legacyAllSets = file?.LegacyShowAll == true;
            _legacyAllSingleSelect = file?.LegacyAllSingleSelect ?? true;
            _legacyAllSingleSelectCopy = file?.LegacyAllSingleSelectCopy == true;

            AppLog.Debug($"Наборов серверов: {ServerSets.Count}. Текущий: «{ActiveServerSet.Title}».");

            if (adopted > 0 || file is null)
            {
                _loading = false;
                SaveServers();
                SaveServerSets();
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private string NextSetTitle()
    {
        for (var n = ServerSets.Count + 1; ; n++)
        {
            var title = $"Набор {n}";

            if (ServerSets.All(s => !string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase)))
            {
                return title;
            }
        }
    }

    // ── вкладки ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Новая вкладка в открытом разделе — копирования или команды. <paramref name="archived"/> —
    /// добавили, глядя в архив: ярлык сразу там, а не в основной ленте.
    /// </summary>
    /// <param name="how">Чем добавили — в журнал («кнопкой «+»», «повторным запуском программы»…).</param>
    public Workspace AddWorkspace(string? title = null, bool archived = false, string? how = null)
    {
        var tabs = Tabs;
        var source = tabs.Count > 0 ? ActiveWorkspace : null;

        // режим «PowerShell» новая вкладка берёт у открытой, как и прочие условия
        var pc = source?.LocalPc == true && !source.IsPersonal;

        var workspace = new Workspace(
            Guid.NewGuid().ToString("N"),
            string.IsNullOrWhiteSpace(title) ? NextTitle(tabs) : title.Trim(),
            isMain: tabs.Count == 0);

        workspace.SyncServers(Servers);

        // новая вкладка начинается с условий текущей: те же серверы и те же параметры,
        // но со своим (пустым) списком файлов и своей командой
        workspace.Restore(new WorkspaceState
        {
            RemotePath = source?.RemotePath ?? Settings.LastRemotePath,
            OverwriteFiles = source?.OverwriteFiles ?? Settings.OverwriteFiles,
            PreserveTimestamps = source?.PreserveTimestamps ?? Settings.PreserveTimestamps,
            VerifyChecksums = source?.VerifyChecksums ?? Settings.VerifyChecksums,
            ReplaceWithoutAsking = source?.ReplaceWithoutAsking ?? false,
            ExcludeMasks = source?.ExcludeMasks ?? string.Empty,
            UseGlobalExcludes = source?.UseGlobalExcludes ?? true,
            MatchByDate = source?.MatchByDate ?? false,

            // первая вкладка раздела — «отличающиеся по контрольной сумме», как с чистой установки
            MatchByHash = source?.MatchByHash ?? true,
            LocalPc = pc,
        });

        // новая вкладка проводника открывается там же, где стоит текущая, — как новая вкладка в Windows
        workspace.Explorer = source?.Explorer.Clone() ?? new ExplorerTabState();

        if (source is not null && ReferenceEquals(tabs, MonitorTabs))
        {
            // «Мониторинг»: новая вкладка — без выбранного сервера (новые цели не отмечаются сами), период «Сейчас»;
            // набор серверов — как у открытой
            workspace.CopyPaneFrom(source);
        }
        else if (source is not null)
        {
            // оба набора галочек переезжают на новую вкладку такими же, как были, —
            // во всех наборах серверов, а не только в открытом: у каждого набора своя память
            workspace.SelectServers(source.CopyServers.Where(c => c.IsSelected).Select(c => c.Server.Id));
            workspace.SelectCommandServers(source.CommandServers.Where(c => c.IsSelected).Select(c => c.Server.Id));

            // и тот же набор серверов с тем же одиночным выбором — дальше у неё своя память
            workspace.CopyPaneFrom(source);
        }
        else
        {
            workspace.InitPane(ActiveServerSet.Id, allSets: false, new Dictionary<string, bool>(), showIp: false, showUser: false);
        }

        workspace.IsArchived = archived;

        tabs.Add(workspace);
        SaveWorkspaces();
        UndoJournal.TabAdded(new TabPlace(workspace, SectionOf(workspace), tabs.IndexOf(workspace), null, -1, null, false));

        ActionLog.Info(workspace.IsArchived
            ? $"Добавлена вкладка «{workspace.Title}»{How(how)} — в архиве · всего вкладок {tabs.Count}"
            : $"Добавлена вкладка «{workspace.Title}»{How(how)} · всего вкладок {tabs.Count}", null, SectionOf(workspace), workspace);
        return workspace;
    }

    private static string How(string? how) => string.IsNullOrEmpty(how) ? string.Empty : $" ({how})";

    /// <summary>Мини-терминал — одно окно: лишние могли остаться в файле от прежних версий.</summary>
    private static void KeepOneStep(WorkspaceState state)
    {
        if (state.Commands is { Count: > 1 } steps)
        {
            state.Commands = steps.Take(1).ToList();
        }
    }

    /// <summary>Открытая вкладка «Копирования» — даже когда на экране другой раздел.</summary>
    public Workspace ActiveCopyTab => _active ?? Workspaces[0];

    /// <summary>Открытая вкладка «Скачивания» — даже когда на экране другой раздел.</summary>
    public Workspace ActiveDownloadTab => _activeDownload ?? DownloadTabs[0];

    /// <summary>Открытая вкладка «Проводника» — даже когда на экране другой раздел.</summary>
    public Workspace ActiveExplorerTab => _activeExplorer ?? ExplorerTabs[0];

    /// <summary>Просьба показать вкладку другого раздела: окно переключает раздел и вкладку.</summary>
    public event Action<Workspace>? TabShowRequested;

    public void ShowTab(Workspace tab) => TabShowRequested?.Invoke(tab);

    /// <summary>
    /// Переход в личные команды стрелкой с ярлыка копирования или кнопкой мини-терминала. В «Командах»
    /// только так их и видно; выбор вкладки там переход не меняет, обычным путём — прежняя вкладка.
    /// </summary>
    public void JumpToPersonal(Workspace personal)
    {
        if (_commandBeforeJump is null && !ReferenceEquals(_activeCommand ?? CommandTabs[0], personal))
        {
            _commandBeforeJump = _activeCommand ?? CommandTabs[0];
        }

        _jumpedTo = personal;
    }

    /// <summary>Личная вкладка, на которую перешли: она одна на ленте «Команд». Null — лента обычная.</summary>
    public Workspace? PersonalShown =>
        (_section == AppSection.Command && ReferenceEquals(_activeCommand, _jumpedTo) ? _jumpedTo : null) ?? FilterShown;

    /// <summary>Вкладка, на которой раздел был до перехода.</summary>
    private Workspace CommandBeforeJump => _commandBeforeJump is { IsPersonal: false } before && CommandTabs.Contains(before) ? before : CommandTabs[0];

    /// <summary>Щелчок по кнопке «Команды» из личной вкладки: обычная лента и прежняя вкладка.</summary>
    public void LeaveJump()
    {
        DropUntouchedPersonal();

        if (_jumpedTo is not null && ReferenceEquals(_activeCommand, _jumpedTo))
        {
            ActiveWorkspace = CommandBeforeJump;
        }

        _commandBeforeJump = null;
        _jumpedTo = null;
    }

    private void ReturnFromJump()
    {
        DropUntouchedPersonal();

        if (_jumpedTo is not null && ReferenceEquals(_activeCommand, _jumpedTo))
        {
            _activeCommand = CommandBeforeJump;
            SaveWorkspaces();
        }

        _commandBeforeJump = null;
        _jumpedTo = null;
    }

    /// <summary>Личные вкладки, чьи окна «Команды после копирования» открыты: пустыми они не убираются.</summary>
    private readonly HashSet<Workspace> _personalWindows = new();

    public void PersonalWindowOpened(Workspace personal) => _personalWindows.Add(personal);

    /// <summary>Окно «Команды после копирования» закрыли: пустая только что созданная вкладка убирается, как при уходе.</summary>
    public void PersonalWindowClosed(Workspace personal)
    {
        _personalWindows.Remove(personal);
        DropUntouchedPersonal();
    }

    /// <summary>
    /// Нажали «Создать команды после копирования», сходили в «Команды» и вернулись, ничего не написав:
    /// вкладка как не создавалась — убирается молча, без журнала и отмены, свитч у родителя гаснет.
    /// Личная, в которой что-то уже есть или идёт команда, остаётся.
    /// </summary>
    private void DropUntouchedPersonal()
    {
        // окно её ещё открыто — решится, когда закроют
        if (_freshPersonal is { } open && _personalWindows.Contains(open))
        {
            return;
        }

        var fresh = _freshPersonal;
        _freshPersonal = null;

        if (fresh is null || !CommandTabs.Contains(fresh) || !fresh.AllStepsEmpty || fresh.CommandBatch.HasResults || fresh.IsBusy)
        {
            return;
        }

        CommandTabs.Remove(fresh);
        fresh.Owner?.UnlinkPersonal();
        SaveWorkspaces();
        AppLog.Debug($"Личная вкладка «{fresh.Title}» осталась пустой — убрана.");
    }

    /// <summary>Раздел, к которому относится вкладка.</summary>
    public AppSection SectionOfTab(Workspace tab) => SectionOf(tab);

    /// <summary>
    /// Кнопка «Проводник» в «Серверах»: всегда основная вкладка проводника, новых не заводим.
    /// Справа — домашняя папка этого сервера, слева — «Этот компьютер» со всеми дисками.
    /// </summary>
    public Workspace ExplorerFor(ServerEntry server)
    {
        var tab = ExplorerTabs.FirstOrDefault(t => t.IsMain) ?? ExplorerTabs[0];

        var state = tab.Explorer;
        state.Local.Path = string.Empty;
        state.Local.Focus = string.Empty;
        state.RemoteServerId = server.Id;
        state.Remote.Path = string.Empty;
        state.Remote.Focus = string.Empty;
        state.RemoteActive = true;

        // сервера нет в наборе вкладки — она смотрит на «Все», иначе он не встанет отмеченным
        if (!tab.PaneAllSets && tab.PaneSet is { } set && !set.Servers.Contains(server))
        {
            tab.PickAllSets();
        }

        tab.SelectServers([server.Id]);
        SaveWorkspaces();
        return tab;
    }

    /// <summary>
    /// Команда из проводника («команда здесь», «запустить») — как «Проводник» в «Серверах»:
    /// всегда основная вкладка «Команды», новых не заводим. Слева отмечен только этот сервер,
    /// в первом окне — готовая команда. Сама команда не запускается.
    /// </summary>
    public Workspace CommandFor(ServerEntry server, string command)
    {
        var tab = CommandTabs.FirstOrDefault(t => t.IsMain) ?? CommandTabs[0];

        // сервера нет в наборе вкладки — она смотрит на «Все», иначе он не встанет отмеченным
        if (!tab.PaneAllSets && tab.PaneSet is { } set && !set.Servers.Contains(server))
        {
            tab.PickAllSets();
        }

        tab.SelectCommandServers([server.Id]);
        tab.CommandText = command;
        SaveWorkspaces();
        AppLog.Hint($"Команда для {server.PaneLabel} — в основной вкладке «Команды».");
        return tab;
    }

    /// <summary>
    /// «Добавить в скачивание» из проводника: в основную вкладку «Скачивания», строками ниже
    /// уже имеющихся — список не затирается.
    /// </summary>
    public Workspace MainDownloadTab => DownloadTabs.FirstOrDefault(t => t.IsMain) ?? DownloadTabs[0];

    /// <summary>
    /// Личная командная вкладка для вкладки копирования: пустая, с тем же названием,
    /// серверы берёт у родителя. На ленте «Команды» её нет, туда только переходом.
    /// </summary>
    public Workspace CreatePersonalTab(Workspace copy)
    {
        var personal = new Workspace(Guid.NewGuid().ToString("N"), copy.Title, isMain: false)
        {
            OwnerCopyTabId = copy.Id,
        };

        // при создании — те же наборы и отметки, что у копирования; дальше у личной своя память
        personal.SyncServers(Servers);
        personal.SelectCommandServers(copy.CopyServers.Where(c => c.IsSelected).Select(c => c.Server.Id));
        personal.CopyPaneFrom(copy);

        CommandTabs.Add(personal);
        copy.LinkPersonal(personal);
        SaveWorkspaces();

        // уйдут с неё, не написав ни одной команды, — вкладка уберётся сама
        _freshPersonal = personal;

        AppLog.Hint($"Создана личная вкладка команд для «{copy.Title}».");
        return personal;
    }

    /// <summary>
    /// Перетаскивание ярлыков мышью: вкладка встаёт на место <paramref name="to"/>.
    /// Первая вкладка закреплена: её саму не двигаем и никого перед ней не пускаем —
    /// иначе после перезапуска «основной» станет другая.
    /// </summary>
    public bool MoveWorkspace(Workspace dragged, int to)
    {
        if (dragged.IsMain)
        {
            return false;
        }

        var tabs = TabsOf(dragged);
        var from = tabs.IndexOf(dragged);

        if (from < 0)
        {
            return false;
        }

        to = Math.Clamp(to, 1, tabs.Count - 1);

        if (from == to)
        {
            return false;
        }

        tabs.Move(from, to);

        AppLog.Debug($"Вкладка «{dragged.Title}» переставлена: место {from + 1} → {to + 1}.");
        SaveWorkspaces();
        return true;
    }

    /// <summary>То же для наборов серверов: первый набор закреплён по той же причине.</summary>
    public bool MoveServerSet(ServerSet dragged, int to)
    {
        var from = ServerSets.IndexOf(dragged);

        if (from < 0)
        {
            return false;
        }

        to = Math.Clamp(to, 0, ServerSets.Count - 1);

        if (from == to)
        {
            return false;
        }

        ServerSets.Move(from, to);
        SaveServerSets();
        return true;
    }

    /// <summary>
    /// Перетаскивание сервера в панели «Целевые сервера»: встаёт на место <paramref name="target"/>.
    /// Порядок у серверов один — его видят панели всех вкладок и таблица на «Серверах».
    /// </summary>
    public bool MoveServer(ServerEntry dragged, ServerEntry target)
    {
        var from = Servers.IndexOf(dragged);
        var to = Servers.IndexOf(target);

        if (from < 0 || to < 0 || from == to)
        {
            return false;
        }

        // остальное перестроится по сигналу списка: наборы, панели вкладок
        Servers.Move(from, to);
        SaveServers();

        // таблица на «Серверах», отсортированная по столбцу, новый порядок не показала бы
        GridSort.Reset("servers");

        AppLog.Debug($"Сервер «{dragged.Display}» переставлен: место {from + 1} → {to + 1}.");
        return true;
    }

    /// <summary>
    /// Вкладка, что открывается вместо закрытой: ближайшая слева в той же ленте (основной или
    /// архива), нет её — справа. Закрыли последнюю в архиве — основная вкладка раздела.
    /// Личных на лентах нет, они не в счёт.
    /// </summary>
    private static Workspace NeighborInStrip(IList<Workspace> tabs, int index, bool archived)
    {
        bool Same(Workspace t) => t.IsArchived == archived && !t.IsPersonal;

        for (var i = Math.Min(index, tabs.Count) - 1; i >= 0; i--)
        {
            if (Same(tabs[i]))
            {
                return tabs[i];
            }
        }

        for (var i = index; i < tabs.Count; i++)
        {
            if (Same(tabs[i]))
            {
                return tabs[i];
            }
        }

        return tabs[0];
    }

    public bool RemoveWorkspace(Workspace workspace)
    {
        if (workspace.IsMain)
        {
            AppLog.Hint("Первую вкладку закрыть нельзя.", LogLevel.Warning);
            return false;
        }

        if (workspace.IsContentLocked)
        {
            workspace.BlockedByLock();
            return false;
        }

        if (workspace.IsBusy)
        {
            AppLog.Hint($"Вкладка «{workspace.Title}» занята операцией — сначала дождитесь её окончания.", LogLevel.Warning);
            return false;
        }

        // личная вкладка уходит вместе с вкладкой копирования — сама по себе она ничья
        if (workspace.Personal is { IsBusy: true } busy)
        {
            AppLog.Hint($"Личная вкладка «{busy.Title}» занята командой — сначала дождитесь её окончания.", LogLevel.Warning);
            return false;
        }

        var tabs = TabsOf(workspace);
        var index = tabs.IndexOf(workspace);

        if (index < 0)
        {
            return false;
        }

        // после удаления вкладка уже не знает, откуда она, — запомнить заранее
        var place = new TabPlace(
            workspace,
            SectionOf(workspace),
            index,
            workspace.Personal,
            workspace.Personal is { } own ? CommandTabs.IndexOf(own) : -1,
            workspace.Owner,
            workspace.Owner?.AfterCopyEnabled ?? false);

        if (workspace.Personal is { } personal)
        {
            if (ReferenceEquals(_activeCommand, personal))
            {
                _activeCommand = CommandTabs[0];
            }

            CommandTabs.Remove(personal);
        }

        tabs.Remove(workspace);
        workspace.StopWatching();

        // закрыли личную — у родителя свитч гаснет
        workspace.Owner?.UnlinkPersonal();

        var wasJumped = ReferenceEquals(workspace, _jumpedTo) && ReferenceEquals(_activeCommand, workspace);

        if (ReferenceEquals(_active, workspace) || ReferenceEquals(_activeCommand, workspace)
            || ReferenceEquals(_activeDownload, workspace) || ReferenceEquals(_activeExplorer, workspace)
            || ReferenceEquals(_activeMonitor, workspace))
        {
            // соседа — из той же ленты: архивные вкладки лежат в том же списке, и сосед по списку
            // мог оказаться архивным — тогда лента шла за ним и сама открывала архив.
            // Закрыли личную, на которую перешли, — вид кончился, раздел на прежней вкладке
            ActiveWorkspace = wasJumped
                ? CommandBeforeJump
                : NeighborInStrip(tabs, index, workspace.IsArchived);
        }

        SaveWorkspaces();
        UndoJournal.TabClosed(place);
        ActionLog.Info($"Вкладка «{workspace.Title}» закрыта", null, place.Section);

        // закрыли личную, на которой стояли, — назад туда, откуда в неё пришли: к её вкладке копирования
        if (wasJumped && place.Owner is { } back)
        {
            ShowTab(back);
        }

        return true;
    }

    /// <summary>Вкладка, что стоит сейчас в лентах; нет — она закрыта.</summary>
    public Workspace? LiveTab(string id) => AllWorkspaces.FirstOrDefault(w => w.Id == id);

    /// <summary>Закрытая вкладка из файла отмены: пока её не вернули, в лентах её нет и за файлами она не следит.</summary>
    public Workspace RebuildTab(WorkspaceState state)
    {
        var tab = new Workspace(state.Id, state.Title, isMain: false);

        tab.SyncServers(Servers);
        tab.SelectServers(state.SelectedServerIds ?? []);
        tab.SelectCommandServers(state.CommandServerIds ?? []);
        tab.Restore(state);
        tab.StopWatching();

        return tab;
    }

    /// <summary>Вернуть закрытую вкладку на её место — ту же самую, с её терминалом и содержимым.</summary>
    public void ReopenTab(TabPlace place)
    {
        var tabs = TabsFor(place.Section);
        tabs.Insert(Math.Min(place.Index, tabs.Count), place.Tab);
        place.Tab.SyncServers(Servers);
        place.Tab.ResumeWatching();

        if (place.Personal is { } personal)
        {
            CommandTabs.Insert(Math.Clamp(place.PersonalIndex, 0, CommandTabs.Count), personal);
            personal.SyncServers(Servers);
        }

        place.Owner?.LinkPersonal(place.Tab.Id, place.OwnerEnabled);
        place.Tab.RaiseChain();

        if (place.Section == Section)
        {
            // на ленте личной нет: вернулась — открыта тем же видом, что при переходе
            if (place.Tab.IsPersonal)
            {
                JumpToPersonal(place.Tab);
            }

            ActiveWorkspace = place.Tab;
        }

        SaveWorkspaces();
    }

    /// <summary>Серверы и наборы — для отмены действий.</summary>
    public ServersContent CaptureServers() => new(
        Servers.Select(s => (s, s.Snapshot())).ToList(),
        ServerSets.Select(s => (s, s.Title, s.IsArchived)).ToList());

    /// <summary>
    /// Отмена или возврат на «Серверах»: только то, что менял сам шаг, ведь память у каждого набора своя и
    /// правки других наборов могли быть позже. Сервер, которого не было, приходит на вкладки без отметки,
    /// как любой новый.
    /// </summary>
    public void ApplyServers(ServersContent from, ServersContent to)
    {
        for (var i = 0; i < to.Sets.Count; i++)
        {
            var (set, title, archived) = to.Sets[i];
            var was = from.Sets.FirstOrDefault(s => ReferenceEquals(s.Set, set));

            if (was.Set is null && !ServerSets.Contains(set))
            {
                ServerSets.Insert(Math.Min(i, ServerSets.Count), set);
            }

            if (was.Set is null || was.Title != title || was.Archived != archived)
            {
                set.Title = title;
                set.IsArchived = archived;
            }
        }

        foreach (var (gone, _) in from.Servers.Where(s => to.Servers.All(t => !ReferenceEquals(t.Entry, s.Entry))))
        {
            Servers.Remove(gone);
        }

        for (var i = 0; i < to.Servers.Count; i++)
        {
            var (entry, fields) = to.Servers[i];
            var was = from.Servers.FirstOrDefault(s => ReferenceEquals(s.Entry, entry));

            if (was.Entry is null)
            {
                entry.RestoreFrom(fields);

                if (!Servers.Contains(entry))
                {
                    Servers.Insert(Math.Min(i, Servers.Count), entry);
                }
            }
            else if (was.Fields.Signature() != fields.Signature())
            {
                entry.RestoreFrom(fields);
            }
        }

        // порядок трогаем, только если шаг менял именно его
        var serversBefore = from.Servers.Select(s => s.Entry).Where(e => to.Servers.Any(t => ReferenceEquals(t.Entry, e)));
        var serversAfter = to.Servers.Select(s => s.Entry).Where(e => from.Servers.Any(f => ReferenceEquals(f.Entry, e)));

        if (!serversBefore.SequenceEqual(serversAfter))
        {
            for (var i = 0; i < to.Servers.Count; i++)
            {
                var index = Servers.IndexOf(to.Servers[i].Entry);

                if (index >= 0 && index != i && i < Servers.Count)
                {
                    Servers.Move(index, i);
                }
            }
        }

        var setsBefore = from.Sets.Select(s => s.Set).Where(e => to.Sets.Any(t => ReferenceEquals(t.Set, e)));
        var setsAfter = to.Sets.Select(s => s.Set).Where(e => from.Sets.Any(f => ReferenceEquals(f.Set, e)));

        if (!setsBefore.SequenceEqual(setsAfter))
        {
            for (var i = 0; i < to.Sets.Count; i++)
            {
                var index = ServerSets.IndexOf(to.Sets[i].Set);

                if (index >= 0 && index != i && i < ServerSets.Count)
                {
                    ServerSets.Move(index, i);
                }
            }
        }

        foreach (var (gone, _, _) in from.Sets.Where(s => to.Sets.All(t => !ReferenceEquals(t.Set, s.Set))))
        {
            var index = ServerSets.IndexOf(gone);

            if (index < 0)
            {
                continue;
            }

            ServerSets.Remove(gone);

            if (ReferenceEquals(_activeSet, gone))
            {
                ActiveServerSet = NeighborSet(index, gone.IsArchived);
            }
        }

        ServersRegrouped();
        SaveServerSets();
        RaisePane();
    }

    /// <summary>
    /// Ярлык — в архив или из архива обратно в основную ленту. Вкладка не меняется ничем, кроме
    /// того, в какой ленте её ярлык. Была открыта — открывается соседняя в той же ленте, а если
    /// там больше никого, вкладка остаётся открытой и лента уходит вслед за ней.
    /// </summary>
    public bool SetArchived(Workspace workspace, bool archived)
    {
        if (archived && workspace.IsMain)
        {
            AppLog.Hint("Основная вкладка в архив не убирается.", LogLevel.Warning);
            return false;
        }

        if (archived && workspace.IsPersonal)
        {
            AppLog.Hint("Личная вкладка в архив не убирается.", LogLevel.Warning);
            return false;
        }

        var tabs = TabsOf(workspace);
        var index = tabs.IndexOf(workspace);

        if (index < 0 || workspace.IsArchived == archived)
        {
            return false;
        }

        var wasOpen = ReferenceEquals(_active, workspace) || ReferenceEquals(_activeCommand, workspace)
            || ReferenceEquals(_activeDownload, workspace) || ReferenceEquals(_activeExplorer, workspace)
            || ReferenceEquals(_activeMonitor, workspace);

        // сначала открыть соседнюю в той же ленте, потом перенести ярлык: лента не остаётся без выбранного
        if (wasOpen
            && (tabs.Take(index).LastOrDefault(t => t.IsArchived == workspace.IsArchived && !t.IsPersonal)
                ?? tabs.Skip(index + 1).FirstOrDefault(t => t.IsArchived == workspace.IsArchived && !t.IsPersonal)) is { } next)
        {
            ActiveWorkspace = next;
        }

        workspace.IsArchived = archived;

        SaveWorkspaces();
        ActionLog.Info(archived
            ? $"Вкладка «{workspace.Title}» — в архиве, работает как прежде"
            : $"Вкладка «{workspace.Title}» — снова в основной ленте", null, SectionOf(workspace), workspace);
        ArchiveChanged?.Invoke(workspace);
        return true;
    }

    /// <summary>Ярлык перешёл между основной лентой и архивом — окно перестраивает ленту.</summary>
    public event Action<Workspace>? ArchiveChanged;

    /// <summary>
    /// Набор серверов — в архив или обратно, как вкладка: работает как прежде, меняется только
    /// лента, где виден ярлык. Последний набор основной ленты в архив не уходит.
    /// </summary>
    public bool SetArchived(ServerSet set, bool archived)
    {
        var index = ServerSets.IndexOf(set);

        if (index < 0 || set.IsArchived == archived)
        {
            return false;
        }

        if (archived && ServerSets.Count(s => !s.IsArchived) <= 1)
        {
            AppLog.Hint("Последний набор в ленте в архив не убирается.", LogLevel.Warning);
            return false;
        }

        // открытый набор уходит — выбранная таблица открывает соседа из той же ленты
        if (ReferenceEquals(ActiveServerSet, set))
        {
            var next = NeighborSet(index, set.IsArchived);

            if (!ReferenceEquals(next, set))
            {
                ActiveServerSet = next;
            }
        }

        set.IsArchived = archived;
        RaiseSetsCanClose();
        SaveServerSets();

        ActionLog.Info(archived
            ? $"Набор «{set.Title}» — в архиве, работает как прежде"
            : $"Набор «{set.Title}» — снова в основной ленте", null, AppSection.Servers);
        SetArchiveChanged?.Invoke(set);
        return true;
    }

    /// <summary>Набор ушёл в архив или вернулся — окно перестраивает ленту наборов.</summary>
    public event Action<ServerSet>? SetArchiveChanged;

    /// <summary>Сосед в той же ленте: слева, а нет — справа; нет и его — любой набор.</summary>
    private ServerSet NeighborSet(int index, bool archived) =>
        ServerSets.Take(index).LastOrDefault(s => s.IsArchived == archived)
        ?? ServerSets.Skip(index + 1).FirstOrDefault(s => s.IsArchived == archived)
        ?? ServerSets.FirstOrDefault(s => !s.IsArchived)
        ?? ServerSets[0];

    private void RaiseSetsCanClose()
    {
        foreach (var set in ServerSets)
        {
            set.RaiseCanClose();
        }
    }

    public void SaveWorkspaces()
    {
        if (_loading || !TabsLoaded)
        {
            return;
        }

        UndoJournal.Touch();

        WriteJson(AppPaths.WorkspacesFile, new WorkspacesFile
        {
            ActiveId = (_active ?? Workspaces[0]).Id,
            Workspaces = Workspaces.Select(w => w.ToState()).ToList(),
            ActiveCommandId = (_activeCommand ?? CommandTabs[0]).Id,
            CommandTabs =CommandTabs.Select(w => w.ToState()).ToList(),
            ActiveDownloadId = (_activeDownload ?? DownloadTabs[0]).Id,
            DownloadTabs = DownloadTabs.Select(w => w.ToState()).ToList(),
            // вкладка-фильтр живёт, пока её не покинули: в файл — та, что была до неё
            ActiveExplorerId = (_activeExplorer is { FilterOf: null } explorer ? explorer : _explorerBeforeFilter ?? ExplorerTabs[0]).Id,
            ExplorerTabs = ExplorerTabs.Where(w => w.FilterOf is null).Select(w => w.ToState()).ToList(),
            LastInStripIds = _lastInStrip.Select(p => LastInStrip(p.Key.Tabs, p.Key.Archived)?.Id).OfType<string>().ToList(),
            ActiveMonitorId = (_activeMonitor ?? MonitorTabs[0]).Id,
            MonitorTabs = MonitorTabs.Select(w => w.ToState()).ToList(),
        });
    }

    // ── фильтр галочками в «Проводнике» ────────────────────────────────────────

    /// <summary>Открытая вкладка-фильтр «Проводника»; null — её нет.</summary>
    private Workspace? _filterTab;

    /// <summary>Вкладка «Проводника», открытая до фильтра: на неё раздел вернётся.</summary>
    private Workspace? _explorerBeforeFilter;

    /// <summary>
    /// «Открыть в проводнике» из исключений копирования: в «Проводнике» — одна вкладка с тем же названием,
    /// корень — строки всех окон (у нескольких окон — папка на каждое). Тускло-оранжевая рамка и «Назад», как у личной вкладки команд.
    /// </summary>
    public void OpenExplorerFilter(Workspace source)
    {
        CloseExplorerFilter();

        var tab = new Workspace(Guid.NewGuid().ToString("N"), source.Title, isMain: false)
        {
            OwnerCopyTabId = source.Id,
            FilterOf = new ExplorerFilter(source),
        };

        // дерево папок — сразу открыто: по нему и отмечают
        tab.Explorer.Local.ShowTree = true;

        _explorerBeforeFilter = _activeExplorer is { FilterOf: null } before ? before : ExplorerTabs[0];
        _filterTab = tab;
        ExplorerTabs.Add(tab);
        ActiveWorkspace = tab;
        ShowTab(tab);
    }

    /// <summary>
    /// Раздел, который запомнить при закрытии окна. Из вкладки-фильтра — раздел и вкладка, откуда в него пришли:
    /// сама она в файл не пишется, и после запуска человек оказывается там, где начинал.
    /// </summary>
    public AppSection SectionToRemember()
    {
        // несохранённые галочки фильтра пропадают: сохраняет их только окно исключений
        if (FilterShown is not { FilterOf: { } filter })
        {
            return _section;
        }

        var section = SectionOfTab(filter.Source);

        if (section == AppSection.Download)
        {
            _activeDownload = filter.Source;
        }
        else
        {
            _active = filter.Source;
        }

        SaveWorkspaces();
        return section;
    }

    /// <summary>Вкладка-фильтр, на которую перешли: она одна на ленте «Проводника». Null — лента обычная.</summary>
    private Workspace? FilterShown => _section == AppSection.Explorer && _filterTab is { } tab && ReferenceEquals(_activeExplorer, tab) ? tab : null;

    /// <summary>
    /// Вкладку-фильтр покинули. Её галочки — черновик: окно знает, вернуть ли человека в окно исключений,
    /// где их сохраняют.
    /// </summary>
    public event Action<ExplorerFilter>? ExplorerFilterLeft;

    private void Left(Workspace tab)
    {
        if (tab.FilterOf is { } filter)
        {
            ExplorerFilterLeft?.Invoke(filter);
        }
    }

    /// <summary>
    /// Ушли из вкладки-фильтра — «Назад», другой раздел, кнопка «Проводник»: сама вкладка убирается, раздел
    /// возвращается на прежнюю, галочки ждут «Сохранить» в окне исключений.
    /// </summary>
    public void CloseExplorerFilter()
    {
        if (_filterTab is not { } tab)
        {
            return;
        }

        // фильтр на экране — раздел переключается на прежнюю вкладку, а вкладку-фильтр убирает выбор вкладки
        if (_section == AppSection.Explorer && ReferenceEquals(_activeExplorer, tab))
        {
            ActiveWorkspace = _explorerBeforeFilter is { } shown && ExplorerTabs.Contains(shown) ? shown : ExplorerTabs[0];
            return;
        }

        Left(tab);
        _filterTab = null;

        if (ReferenceEquals(_activeExplorer, tab))
        {
            _activeExplorer = _explorerBeforeFilter is { } before && ExplorerTabs.Contains(before) ? before : ExplorerTabs[0];
        }

        ExplorerTabs.Remove(tab);
        _explorerBeforeFilter = null;
        SaveWorkspaces();
    }

    /// <summary>Вкладки всех разделов загружены — до этого сохранять и переключать нечего.</summary>
    internal bool TabsLoaded =>
        Workspaces.Count > 0 && CommandTabs.Count > 0 && DownloadTabs.Count > 0 && ExplorerTabs.Count > 0 && MonitorTabs.Count > 0;

    // ── сохранение ─────────────────────────────────────────────────────────────

    public void MarkDirty() => _dirty = true;

    public void SaveServers()
    {
        // в servers.json отметки остаются от копирования первой вкладки — набор для команды
        // живёт только в workspaces.json, иначе два набора спорили бы за одно поле
        var main = Workspaces.FirstOrDefault(w => w.IsMain);

        if (main is not null)
        {
            foreach (var check in main.CopyServers)
            {
                check.Server.IsSelected = check.IsSelected;
            }
        }

        UndoJournal.Touch();

        WriteJson(AppPaths.ServersFile, Servers.ToList());
        _dirty = false;
    }

    public void SaveSettings() => WriteJson(AppPaths.SettingsFile, Settings);

    /// <summary>
    /// Общие исключения — для всех вкладок «Копирования», «Проводника» и «Скачивания», вдобавок
    /// к своим у вкладки. Сменились — каждая вкладка перекрашивает значок своей кнопки.
    /// </summary>
    public string GlobalExcludeMasks
    {
        get => Settings.GlobalExcludeMasks ?? string.Empty;
        set
        {
            value ??= string.Empty;

            if (value == GlobalExcludeMasks)
            {
                return;
            }

            Settings.GlobalExcludeMasks = value;
            SaveSettings();

            foreach (var tab in AllWorkspaces)
            {
                tab.RaiseGlobalExcludes();
            }
        }
    }

    public void SaveAll()
    {
        SaveServers();
        SaveSettings();
        SaveServerSets();
        SaveWorkspaces();
    }

    public void SaveIfDirty()
    {
        if (_dirty)
        {
            SaveServers();
        }
    }

    private void LoadWorkspaces()
    {
        _loading = true;

        try
        {
            var file = ReadJson<WorkspacesFile>(AppPaths.WorkspacesFile);
            var states = file?.Workspaces ?? new List<WorkspaceState>();

            // вкладки, сохранённые при общей галочке «Сохранять лог», берут её значение себе
            Workspace.LegacyKeepLog = Settings.KeepOutputLog;

            if (states.Count == 0)
            {
                states.Add(MigrateFromSettings());
            }

            for (var i = 0; i < states.Count; i++)
            {
                var state = states[i];
                var workspace = new Workspace(
                    string.IsNullOrWhiteSpace(state.Id) ? Guid.NewGuid().ToString("N") : state.Id,
                    string.IsNullOrWhiteSpace(state.Title) ? (i == 0 ? "Основная" : $"Вкладка {i + 1}") : state.Title,
                    isMain: i == 0);

                workspace.SyncServers(Servers);
                workspace.SelectServers(state.SelectedServerIds);

                // файл старого формата: набора для команды в нём нет — берём тот же, что у копирования,
                // чтобы после обновления вкладки работали ровно как раньше
                workspace.SelectCommandServers(state.CommandServerIds ?? state.SelectedServerIds);
                KeepOneStep(state);
                workspace.Restore(state);
                InitLegacyPane(workspace, state, copying: true);
                InitLegacyTerminalChecks(workspace, state, AppSection.Files);

                Workspaces.Add(workspace);
            }

            _active = Workspaces.FirstOrDefault(w => w.Id == file?.ActiveId) ?? Workspaces[0];

            // вкладки команды. Файл без них — из версии, где на «Команде» работала основная
            // вкладка копирования: её команда и отметки переезжают в первую командную
            var commandStates = file?.CommandTabs ?? new List<WorkspaceState>();
            var migrated = commandStates.Count == 0;

            if (migrated)
            {
                var main = Workspaces[0];

                commandStates.Add(new WorkspaceState
                {
                    Title = "Основная",
                    IsMain = true,
                    CommandServerIds = main.CommandServers.Where(c => c.IsSelected).Select(c => c.Server.Id).ToList(),
                    CommandText = main.CommandText,
                    UseSudo = main.UseSudo,
                });
            }

            for (var i = 0; i < commandStates.Count; i++)
            {
                var state = commandStates[i];
                var tab = new Workspace(
                    string.IsNullOrWhiteSpace(state.Id) ? Guid.NewGuid().ToString("N") : state.Id,
                    string.IsNullOrWhiteSpace(state.Title) ? (i == 0 ? "Основная" : $"Вкладка {i + 1}") : state.Title,
                    isMain: i == 0);

                tab.SyncServers(Servers);
                tab.SelectCommandServers(state.CommandServerIds ?? new List<string>());
                tab.Restore(state);
                InitLegacyPane(tab, state, copying: false);
                InitLegacyTerminalChecks(tab, state, AppSection.Command);

                CommandTabs.Add(tab);
            }

            _activeCommand = CommandTabs.FirstOrDefault(w => w.Id == file?.ActiveCommandId) ?? CommandTabs[0];

            // вкладки скачивания. Файл без них — из версии, где раздела не было: одна пустая основная
            var downloadStates = file?.DownloadTabs ?? new List<WorkspaceState>();

            if (downloadStates.Count == 0)
            {
                downloadStates.Add(new WorkspaceState
                {
                    Title = "Основная",
                    IsMain = true,
                    SelectedServerIds = Workspaces[0].CopyServers.Where(c => c.IsSelected).Select(c => c.Server.Id).ToList(),
                    PreserveTimestamps = true,
                    OverwriteFiles = true,
                });
            }

            for (var i = 0; i < downloadStates.Count; i++)
            {
                var state = downloadStates[i];
                var tab = new Workspace(
                    string.IsNullOrWhiteSpace(state.Id) ? Guid.NewGuid().ToString("N") : state.Id,
                    string.IsNullOrWhiteSpace(state.Title) ? (i == 0 ? "Основная" : $"Вкладка {i + 1}") : state.Title,
                    isMain: i == 0);

                tab.SyncServers(Servers);
                tab.SelectServers(state.SelectedServerIds ?? new List<string>());
                KeepOneStep(state);
                tab.Restore(state);
                InitLegacyPane(tab, state, copying: true);
                InitLegacyTerminalChecks(tab, state, AppSection.Download);

                DownloadTabs.Add(tab);
            }

            _activeDownload = DownloadTabs.FirstOrDefault(w => w.Id == file?.ActiveDownloadId) ?? DownloadTabs[0];

            // вкладки проводника. Файл без них — из версии, где раздела не было: одна основная
            // на том же сервере, что отмечен первым у первой вкладки копирования
            var explorerStates = file?.ExplorerTabs ?? new List<WorkspaceState>();

            if (explorerStates.Count == 0)
            {
                explorerStates.Add(new WorkspaceState
                {
                    Title = "Основная",
                    IsMain = true,
                    SelectedServerIds = Workspaces[0].CopyServers.Where(c => c.IsSelected).Select(c => c.Server.Id).Take(1).ToList(),
                    PreserveTimestamps = true,
                    OverwriteFiles = true,
                });
            }

            for (var i = 0; i < explorerStates.Count; i++)
            {
                var state = explorerStates[i];
                var tab = new Workspace(
                    string.IsNullOrWhiteSpace(state.Id) ? Guid.NewGuid().ToString("N") : state.Id,
                    string.IsNullOrWhiteSpace(state.Title) ? (i == 0 ? "Основная" : $"Вкладка {i + 1}") : state.Title,
                    isMain: i == 0);

                tab.SyncServers(Servers);
                tab.SelectServers(state.SelectedServerIds ?? new List<string>());
                tab.Restore(state);
                InitLegacyPane(tab, state, copying: true);
                InitLegacyTerminalChecks(tab, state, AppSection.Explorer);

                ExplorerTabs.Add(tab);
            }

            _activeExplorer = ExplorerTabs.FirstOrDefault(w => w.Id == file?.ActiveExplorerId) ?? ExplorerTabs[0];

            // вкладки «Мониторинга». Файл без них — из версии, где у раздела была одна скрытая вкладка (MonitorTab,
            // период — в настройках): она становится первой, с тем же сервером и периодом. Нет и её — одна основная,
            // сервер не выбран, набор как у первой вкладки копирования
            var monitorStates = file?.MonitorTabs ?? new List<WorkspaceState>();
            var legacyMonitor = monitorStates.Count == 0;

            if (legacyMonitor)
            {
                var first = file?.MonitorTab ?? new WorkspaceState();
                first.Id = string.Empty;
                first.Title = "Основная";
                first.IsMain = true;
                first.IsArchived = false;
                first.MonitorRange ??= Settings.MonitorRange;
                monitorStates.Add(first);
            }

            for (var i = 0; i < monitorStates.Count; i++)
            {
                var state = monitorStates[i];
                var tab = new Workspace(
                    string.IsNullOrWhiteSpace(state.Id) ? Guid.NewGuid().ToString("N") : state.Id,
                    string.IsNullOrWhiteSpace(state.Title) ? (i == 0 ? "Основная" : $"Вкладка {i + 1}") : state.Title,
                    isMain: i == 0);

                tab.SyncServers(Servers);
                // все отмеченные, как у других разделов: у каждого набора вкладки свой выбранный, а сервер вкладки —
                // отмеченный в открытом наборе. Брался только первый из файла — им бывал выбранный в другом наборе,
                // и сервер открытого набора терялся при каждом перезапуске (24.11)
                tab.SelectServers(state.SelectedServerIds ?? []);
                tab.Restore(state);

                if (legacyMonitor && file?.MonitorTab is null)
                {
                    tab.CopyPaneFrom(Workspaces[0]);
                }

                MonitorTabs.Add(tab);
            }

            _activeMonitor = MonitorTabs.FirstOrDefault(w => w.Id == file?.ActiveMonitorId) ?? MonitorTabs[0];
            _paneMigrated |= legacyMonitor;

            // связки, у которых пропала одна сторона, распускаем: личная без родителя становится обычной
            foreach (var copy in Workspaces.Concat(DownloadTabs).Where(w => w.AfterCopyTabId.Length > 0 && w.Personal is null))
            {
                copy.UnlinkPersonal();
            }

            foreach (var orphan in CommandTabs.Where(t => t.IsPersonal && t.Owner?.Personal != t))
            {
                orphan.OwnerCopyTabId = string.Empty;
            }

            // в архиве личных больше нет: лент у них нет вообще
            foreach (var personal in CommandTabs.Where(t => t.IsPersonal))
            {
                personal.IsArchived = false;
            }

            // закрыли программу на личной вкладке — откроется тем же видом
            if (_activeCommand is { IsPersonal: true })
            {
                _jumpedTo = _activeCommand;
            }

            // значок архива возвращает туда, где был фокус в прошлый раз; открытые вкладки — последние в своих лентах
            var lastIds = (file?.LastInStripIds ?? []).ToHashSet(StringComparer.Ordinal);

            foreach (var tab in AllWorkspaces.Where(w => lastIds.Contains(w.Id))
                .Concat([_active!, _activeCommand!, _activeDownload!, _activeExplorer!, _activeMonitor!]))
            {
                RememberInStrip(tab);
            }

            AppLog.Debug($"Вкладок копирования: {Workspaces.Count}, команды: {CommandTabs.Count}, "
                + $"скачивания: {DownloadTabs.Count}, проводника: {ExplorerTabs.Count}, мониторинга: {MonitorTabs.Count}.");
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>
    /// Вкладкам перенесли общий выбор из прежней версии. Сохраняем их сразу: файл наборов
    /// общий выбор больше не пишет, и при следующем его сохранении перенести было бы уже нечего.
    /// </summary>
    private bool _paneMigrated;

    /// <summary>
    /// Вкладка из файла прежней версии, где набор, «Все» и одиночный выбор были общими:
    /// она получает то, что было выбрано, — после обновления всё выглядит как раньше.
    /// </summary>
    private void InitLegacyPane(Workspace workspace, WorkspaceState state, bool copying)
    {
        // галочки «IP» и «User» до 2.0.9 были у раздела — вкладка получает галочки своего раздела
        var showIp = copying ? Settings.PaneShowIpFiles : Settings.PaneShowIpCommand;
        var showUser = copying ? Settings.PaneShowUserFiles : Settings.PaneShowUserCommand;

        if (state.PaneSetId is not null)
        {
            if (state.PaneShowIp is null)
            {
                _paneMigrated = true;
                workspace.InitView(showIp, showUser);
            }

            return;
        }

        _paneMigrated = true;

        // одиночный выбор был у каждого набора свой (общий для всех вкладок) — у каждого набора он и остаётся
        var singleFor = ServerSets.ToDictionary(
            s => s.Id,
            s => copying ? s.SingleSelectCopy : s.SingleSelect,
            StringComparer.Ordinal);
        singleFor["*"] = copying ? _legacyAllSingleSelectCopy : _legacyAllSingleSelect;

        workspace.InitPane(ActiveServerSet.Id, _legacyAllSets, singleFor, showIp, showUser);
    }

    /// <summary>Первый запуск после обновления: старые общие настройки становятся первой вкладкой.</summary>
    private WorkspaceState MigrateFromSettings() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Title = "Основная",
        IsMain = true,
        SelectedServerIds = Servers.Where(s => s.IsSelected).Select(s => s.Id).ToList(),
        CopyList = Settings.CopyList.ToList(),
        RemotePath = Settings.LastRemotePath,
        OverwriteFiles = Settings.OverwriteFiles,
        PreserveTimestamps = Settings.PreserveTimestamps,
        VerifyChecksums = Settings.VerifyChecksums,

        // с чистой установки копируются только отличающиеся по контрольной сумме
        MatchByHash = true,
    };

    /// <summary>
    /// «Вкладка N»: N — следующий за числом ярлыков в основной ленте. Личные вкладки копирования и архив не в счёт —
    /// их на ленте не видно, и номер выходил больше, чем вкладок. Занятое имя (хоть в архиве) пропускается.
    /// </summary>
    private static string NextTitle(IList<Workspace> tabs)
    {
        for (var n = tabs.Count(w => !w.IsPersonal && !w.IsArchived) + 1; ; n++)
        {
            var title = $"Вкладка {n}";

            if (tabs.All(w => !string.Equals(w.Title, title, StringComparison.OrdinalIgnoreCase)))
            {
                return title;
            }
        }
    }

    private void OnServersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var item in e.NewItems?.OfType<ServerEntry>() ?? [])
        {
            Track(item);
        }

        foreach (var item in e.OldItems?.OfType<ServerEntry>() ?? [])
        {
            item.PropertyChanged -= OnServerPropertyChanged;
        }

        foreach (var set in ServerSets)
        {
            set.Sync(Servers);
        }

        // новый сервер не отмечается нигде — ни на одной вкладке, ни в одном разделе
        foreach (var workspace in AllWorkspaces)
        {
            workspace.SyncServers(Servers);
        }

        SaveWorkspaces();
        MarkDirty();
    }

    private void Track(ServerEntry entry)
    {
        entry.PropertyChanged -= OnServerPropertyChanged;
        entry.PropertyChanged += OnServerPropertyChanged;
    }

    private void OnServerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ServerEntry.LastStatus) or nameof(ServerEntry.Display))
        {
            return;
        }

        MarkDirty();
    }

    private static T? ReadJson<T>(string path)
        where T : class
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var json = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            AppLog.General(LogLevel.Error, $"Не удалось прочитать {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private static void WriteJson<T>(string path, T value)
    {
        try
        {
            AtomicFile.Write(path, JsonSerializer.Serialize(value, JsonOptions));
        }
        catch (Exception ex)
        {
            AppLog.General(LogLevel.Error, $"Не удалось сохранить {Path.GetFileName(path)}: {ex.Message}");
        }
    }
}
