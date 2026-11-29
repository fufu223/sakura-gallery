using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Features.Reading;

public partial class MiniPlayer : UserControl
{
    private readonly ReadingSession session;
    private bool syncing;

    /// <summary>创建随当前真实音轨显隐的跨页伴读条。宿主将其放在主窗口的 Auto 行中。</summary>
    internal MiniPlayer(ReadingSession session)
    {
        this.session = session;
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        session.Changed += Refresh;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => session.Changed -= Refresh;

    private void Refresh()
    {
        Visibility = session.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        Art.Source = session.Cover;
        Song.Text = Path.GetFileNameWithoutExtension(session.Track);
        syncing = true;
        Gain.Value = session.Volume;
        syncing = false;
    }

    private void OpenMusic(object sender, RoutedEventArgs e) => session.Navigate("music");

    private void Pause(object sender, RoutedEventArgs e)
    {
        if (session.IsPlaying && session.Track is { } path)
        {
            session.Toggle(path);
        }
    }

    private void ChangeVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!syncing && IsLoaded)
        {
            session.Volume = e.NewValue;
        }
    }
}
