using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Animation;

namespace MultiServerSync.Views.Controls;

/// <summary>Какую из двух надписей ярлыка показывает элемент, пока на вкладке идёт работа.</summary>
public enum TitleSwapPart
{
    None,
    Status,
    Title,
}

/// <summary>
/// Пока на вкладке идёт работа, статус и название сменяют друг друга: статус держится дольше, потом
/// растворяется, на его месте проступает название, и обратно. Такт один на всю программу, как у
/// <see cref="BusyPulse"/>: все работающие вкладки меняют надпись разом, и тикает он, только пока есть кому.
/// </summary>
public static class TitleSwap
{
    // поровну: за две секунды читается и то и другое, а ждать название не приходится
    private const double StatusSeconds = 2.0;
    private const double TitleSeconds = 2.0;
    private const double FadeSeconds = 1.2;

    // уходящая надпись гаснет за первые 60% перехода, приходящая проступает за последние 60%:
    // вдвоём на полной яркости они не стоят, буквы друг на друге не рябят
    private const double FadeShare = 0.6;

    public static readonly DependencyProperty PartProperty = DependencyProperty.RegisterAttached(
        "Part", typeof(TitleSwapPart), typeof(TitleSwap), new PropertyMetadata(TitleSwapPart.None, OnPartChanged));

    public static TitleSwapPart GetPart(DependencyObject element) => (TitleSwapPart)element.GetValue(PartProperty);

    public static void SetPart(DependencyObject element, TitleSwapPart value) => element.SetValue(PartProperty, value);

    private static readonly DependencyProperty CountedProperty = DependencyProperty.RegisterAttached(
        "Counted", typeof(TitleSwapPart), typeof(TitleSwap), new PropertyMetadata(TitleSwapPart.None));

    // сам такт — непоказываемый элемент: его прозрачность идёт от 0 (статус) до 1 (название) и обратно
    private static readonly FrameworkElement Clock = new();
    private static readonly Level StatusLevel = new(false);
    private static readonly Level TitleLevel = new(true);
    private static int _count;

    private static void OnPartChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.Loaded -= OnLoadedChanged;
        element.Unloaded -= OnLoadedChanged;
        if ((TitleSwapPart)e.NewValue != TitleSwapPart.None)
        {
            element.Loaded += OnLoadedChanged;
            element.Unloaded += OnLoadedChanged;
        }

        Update(element);
    }

    private static void OnLoadedChanged(object sender, RoutedEventArgs e) => Update((FrameworkElement)sender);

    private static void Update(FrameworkElement element)
    {
        var want = element.IsLoaded ? GetPart(element) : TitleSwapPart.None;
        var had = (TitleSwapPart)element.GetValue(CountedProperty);
        if (want == had)
        {
            return;
        }

        element.SetValue(CountedProperty, want);

        if (had != TitleSwapPart.None)
        {
            BindingOperations.ClearBinding(element, UIElement.OpacityProperty);
            if (--_count == 0)
            {
                Clock.BeginAnimation(UIElement.OpacityProperty, null);
            }
        }

        if (want != TitleSwapPart.None)
        {
            // такт запускается до привязки: первая вкладка начинает со статуса, а не с остатка прошлого круга
            if (++_count == 1)
            {
                Clock.BeginAnimation(UIElement.OpacityProperty, Cycle());
            }

            element.SetBinding(UIElement.OpacityProperty, new Binding(nameof(UIElement.Opacity))
            {
                Source = Clock,
                Converter = want == TitleSwapPart.Title ? TitleLevel : StatusLevel,
            });
        }
    }

    private static DoubleAnimationUsingKeyFrames Cycle()
    {
        var toTitle = StatusSeconds + FadeSeconds;
        var toStatus = toTitle + TitleSeconds;
        var end = toStatus + FadeSeconds;

        var cycle = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromSeconds(end),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        cycle.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(0)));
        cycle.KeyFrames.Add(new LinearDoubleKeyFrame(0, At(StatusSeconds)));
        cycle.KeyFrames.Add(new LinearDoubleKeyFrame(1, At(toTitle)));
        cycle.KeyFrames.Add(new LinearDoubleKeyFrame(1, At(toStatus)));
        cycle.KeyFrames.Add(new LinearDoubleKeyFrame(0, At(end)));

        // надпись меняется медленно — частый пересчёт ни к чему
        Timeline.SetDesiredFrameRate(cycle, 30);
        return cycle;
    }

    private static KeyTime At(double seconds) => KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds));

    /// <summary>Положение такта (0 — статус, 1 — название) в прозрачность одной из двух надписей.</summary>
    private sealed class Level(bool title) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var at = value is double d ? d : 0;
            var part = title
                ? (at - (1 - FadeShare)) / FadeShare
                : 1 - at / FadeShare;
            part = Math.Clamp(part, 0, 1);

            // плавный вход и выход: без рывка в начале и в конце
            return part * part * (3 - 2 * part);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}
