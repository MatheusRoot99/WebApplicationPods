namespace WebApplicationPods.ViewModels
{
    public sealed class MfaViewModel
    {
        public bool Ativado { get; set; }

        public int CodigosRestantes { get; set; }
    }

    public sealed class ConfigurarMfaViewModel
    {
        public string Chave { get; set; } = string.Empty;

        public string QrCodeBase64 { get; set; } = string.Empty;
    }
}