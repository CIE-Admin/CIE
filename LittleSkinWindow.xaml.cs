using System.Windows;

namespace CIE;

public partial class LittleSkinWindow : Window
{
    private readonly CancellationTokenSource _closed = new();
    private LittleSkinLogin? _pending;
    internal LittleSkinLogin? Session { get; private set; }
    public LittleSkinWindow()
    {
        InitializeComponent();
        Closed += (_, _) => { _closed.Cancel(); Secret.Clear(); };
    }

    private async void Submit_Click(object sender, RoutedEventArgs e)
    {
        Submit.IsEnabled = false;
        try
        {
            if (_pending == null)
            {
                if (string.IsNullOrWhiteSpace(Username.Text) || Secret.Password.Length == 0) { Status.Text = "请输入账号和密码。"; return; }
                var request = LittleSkinService.AuthenticateAsync(Username.Text.Trim(), Secret.Password, _closed.Token);
                Secret.Clear();
                _pending = await request;
            }
            if (_pending.SelectedProfile == null)
            {
                if (Roles.SelectedItem is not LittleSkinProfile role)
                {
                    Credentials.Visibility = Visibility.Collapsed;
                    Roles.Visibility = Visibility.Visible;
                    Roles.ItemsSource = _pending.AvailableProfiles;
                    Roles.SelectedIndex = 0;
                    Status.Text = "选择这次要使用的角色。"; Submit.Content = "使用此角色";
                    return;
                }
                _pending = await LittleSkinService.SelectProfileAsync(_pending, role, _closed.Token);
            }
            if (_closed.IsCancellationRequested) return;
            Session = _pending; DialogResult = true;
        }
        catch (OperationCanceledException) { Status.Text = "连接超时或登录已取消。"; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Submit.IsEnabled = true; }
    }
}
