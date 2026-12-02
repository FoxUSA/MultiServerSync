using System.IO;
using System.Windows;
using System.Windows.Media;

namespace MultiServerSync.Services;

/// <summary>
/// Звук об окончании команды или копирования — и на открытой вкладке (с 14.11). Чтобы не частил:
/// после звука 3 секунды тишины (что закончилось в них — один повтор в конце). Короткий запуск на открытой
/// вкладке тоже звучит (с 23.11, по просьбе); молчит только остановленный человеком. Громкость — в «Настройках», 0% выключает.
/// </summary>
public static class FinishSound
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Assets", "yet.mp3");

    /// <summary>
    /// Играющие плееры — до конца звука: локальный собирается сборщиком мусора и замолкает на полуслове.
    /// Плеер новый на каждый звук: один на всё время работы однажды замолкал насовсем (после сна или смены
    /// устройства вывода он остаётся при прежнем), и звук возвращал только перезапуск программы.
    /// </summary>
    private static readonly HashSet<MediaPlayer> Playing = [];

    /// <summary>После звука — тишина: окончания в эти секунды копятся в один повтор в её конце.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

    private static DateTime _quietUntil;
    private static bool _owed;
    private static System.Windows.Threading.DispatcherTimer? _timer;

    /// <summary>Прогоны, чьё следующее окончание звучать не должно: за копированием идут команды — звук один, в их конце.</summary>
    private static readonly HashSet<OperationBatch> Skips = [];

    /// <summary>Следующее окончание этого прогона — без звука (вызывать до NotifyFinished, из любого потока).</summary>
    public static void SkipNext(OperationBatch batch)
    {
        lock (Skips)
        {
            Skips.Add(batch);
        }
    }

    public static void OnFinished(OperationBatch batch)
    {
        // плеер и таймер живут в потоке окна, а прогон мог закончиться в фоне
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => OnFinished(batch)));
            return;
        }

        lock (Skips)
        {
            if (Skips.Remove(batch))
            {
                AppLog.Debug("Звук: копирование закончилось — звук в конце команд после него.");
                return;
            }
        }

        // только прогоны вкладок, не служебные
        if (AppState.Current.OwnerOf(batch) is not { } owner)
        {
            return;
        }

        // «Остановить» нажал сам человек — сообщать не о чем
        if (batch.RunStopped > 0)
        {
            AppLog.Debug($"Звук: молчит — «{owner.Title}» остановлена вручную.");
            return;
        }

        if (DateTime.UtcNow < _quietUntil)
        {
            AppLog.Debug($"Звук: «{owner.Title}» — повтор после паузы.");
            _owed = true;
            return;
        }

        AppLog.Debug($"Звук: «{owner.Title}» закончилась" + (batch.StartedAt is { } at ? $" за {(DateTime.Now - at).TotalSeconds:0.0} с." : "."));
        Ring();
    }

    /// <summary>Звук и пауза за ним; что закончилось в паузу — один повтор в её конце.</summary>
    private static void Ring()
    {
        Play();
        _quietUntil = DateTime.UtcNow + Quiet;

        _timer ??= new System.Windows.Threading.DispatcherTimer { Interval = Quiet };
        _timer.Tick -= OnQuietOver;
        _timer.Tick += OnQuietOver;
        _timer.Stop();
        _timer.Start();
    }

    private static void OnQuietOver(object? sender, EventArgs e)
    {
        _timer?.Stop();

        if (_owed)
        {
            _owed = false;
            Ring();
        }
    }

    /// <summary>Проба после выбора громкости в «Настройках» — играет всегда, кроме 0%.</summary>
    public static void Preview() => Play();

    private static readonly string AlertPath = Path.Combine(AppContext.BaseDirectory, "Assets", "signal.mp3");

    /// <summary>Сигнал «Мониторинга»: раздел сервера покраснел. Громкость та же, что у звука окончания.</summary>
    public static void Alert() => Play(AlertPath);

    private static void Play() => Play(FilePath);

    private static void Play(string path)
    {
        var volume = Math.Clamp(AppState.Current.Settings.FinishSoundVolume, 0, 100);

        if (volume == 0 || !File.Exists(path))
        {
            AppLog.Debug(volume == 0 ? "Звук: громкость 0% — выключен." : "Звук: нет файла " + path);
            return;
        }

        try
        {
            var player = new MediaPlayer();
            Playing.Add(player);

            void Done()
            {
                if (Playing.Remove(player))
                {
                    player.Close();
                }
            }

            player.MediaOpened += (_, _) => AppLog.Debug($"Звук: файл открыт, длина {player.NaturalDuration}, громкость {player.Volume:P0}.");
            player.MediaEnded += (_, _) =>
            {
                AppLog.Debug("Звук: доиграл.");
                Done();
            };

            // сбой плеер не бросает исключением, а сообщает этим событием — без него звук пропадал молча
            player.MediaFailed += (_, e) =>
            {
                AppLog.Debug("Звук окончания не проигрался: " + (e.ErrorException?.Message ?? "плеер не открыл файл"));
                Done();
            };

            player.Open(new Uri(path, UriKind.Absolute));
            player.Volume = volume / 100.0;
            player.Play();

            // MediaEnded не пришёл (устройство пропало посреди звука) — плеер всё равно убирается
            var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            guard.Tick += (_, _) =>
            {
                guard.Stop();

                if (Playing.Contains(player))
                {
                    AppLog.Debug("Звук: за 15 с не доиграл и не сообщил об ошибке — плеер закрыт.");
                }

                Done();
            };
            guard.Start();
        }
        catch (Exception ex)
        {
            // без звука работа не страдает — только отметка в файле журнала
            AppLog.Debug("Звук окончания не проигрался: " + ex.Message);
        }
    }
}
