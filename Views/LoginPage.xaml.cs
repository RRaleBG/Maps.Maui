using Maps.Maui.Services;
namespace Maps.Maui.Views;
public partial class LoginPage : ContentPage
{
 private readonly MobileServerEndpointService endpoints = new();
 private readonly MobileSessionStore sessions = new();
 private MobileAuthClient auth;
 public LoginPage()
 {
  InitializeComponent();
  ServerEntry.Text = endpoints.BaseUrl;
  auth = new MobileAuthClient(endpoints);
 }
 private async void OnCheckServerClicked(object sender, EventArgs e)
 {
  ConnectionStatus.TextColor = Color.FromArgb("#A7C8BE");
  ConnectionStatus.Text = "Provera veze…";
  try
  {
   endpoints.BaseUrl = ServerEntry.Text ?? string.Empty;
   auth = new MobileAuthClient(endpoints);
   using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
   using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
   using var response = await client.GetAsync(endpoints.CreateUri("api/map-packages"), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
   ConnectionStatus.Text = $"Server odgovara · HTTP {(int)response.StatusCode}";
   ConnectionStatus.TextColor = Color.FromArgb("#34D399");
  }
  catch (Exception ex)
  {
   ConnectionStatus.Text = $"Veza nije uspostavljena: {ex.Message}";
   ConnectionStatus.TextColor = Color.FromArgb("#FCA5A5");
  }
 }
 private async void OnLoginClicked(object sender, EventArgs e)
 {
  LoginError.IsVisible = false;
  if (string.IsNullOrWhiteSpace(EmailEntry.Text) || string.IsNullOrWhiteSpace(PasswordEntry.Text))
  { ShowError("Unesite e-mail adresu i lozinku."); return; }
  LoginButton.IsEnabled = false;
  LoginBusy.IsVisible = LoginBusy.IsRunning = true;
  try
  {
   endpoints.BaseUrl = ServerEntry.Text ?? string.Empty;
   auth = new MobileAuthClient(endpoints);
   var session = await auth.LoginAsync(EmailEntry.Text, PasswordEntry.Text);
   await sessions.SaveAsync(session);
   PasswordEntry.Text = string.Empty;
   var window = Application.Current?.Windows.FirstOrDefault();
   if (window is not null) window.Page = new MainPage();
  }
  catch (HttpRequestException ex) { ShowError(ex.Message); }
  catch (TaskCanceledException) { ShowError("Server ne odgovara. Proverite internet vezu i adresu servera."); }
  catch (Exception ex) { ShowError($"Prijava nije uspela: {ex.Message}"); }
  finally { LoginButton.IsEnabled = true; LoginBusy.IsRunning = LoginBusy.IsVisible = false; }
 }
 private void ShowError(string message) { LoginError.Text = message; LoginError.IsVisible = true; }
}