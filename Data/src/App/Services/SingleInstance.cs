using System.IO;
using System.IO.Pipes;

namespace MultiServerSync.Services;

/// <summary>
/// Одна программа — одно окно. Повторный запуск не открывает второе окно, а просит
/// уже работающее показаться (из трея — тоже). Вкладку он не добавляет: ярлык жмут, чтобы
/// достать окно, и лишние «Вкладка N» копились сами (27.11).
/// </summary>
public static class SingleInstance
{
    /// <summary>Слово прежнее: так его понимает и уже запущенная копия старой версии.</summary>
    private const string ShowMessage = "new-tab";

    private static readonly string Key =
        "MultiServerSync." + Environment.UserName.Replace('\\', '_').Replace(' ', '_');

    private static Mutex? _mutex;

    /// <summary>true — эта копия стала главной; false — программа уже запущена.</summary>
    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(initiallyOwned: true, @"Local\" + Key, out var created);

        if (!created)
        {
            _mutex.Dispose();
            _mutex = null;
        }

        return created;
    }

    /// <summary>Просит уже работающую копию показать окно. Несколько попыток: она могла ещё стартовать.</summary>
    public static bool SignalShow(int attempts = 3)
    {
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Key, PipeDirection.Out);
                client.Connect(2000);

                using var writer = new StreamWriter(client) { AutoFlush = true };
                writer.WriteLine(ShowMessage);
                return true;
            }
            catch when (attempt < attempts)
            {
                Thread.Sleep(400);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Слушает запросы от новых копий программы. Обработчик вызывается из фонового потока.</summary>
    public static void StartListener(Action onShow)
    {
        var thread = new Thread(() => Listen(onShow))
        {
            IsBackground = true,
            Name = "control-servers-new-tab",
        };

        thread.Start();
    }

    private static void Listen(Action onShow)
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    Key, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);

                server.WaitForConnection();

                using var reader = new StreamReader(server);

                if (string.Equals(reader.ReadLine()?.Trim(), ShowMessage, StringComparison.Ordinal))
                {
                    onShow();
                }
            }
            catch
            {
                // канал мог оборваться на полуслове — просто ждём следующего клиента
                Thread.Sleep(250);
            }
        }
    }
}
