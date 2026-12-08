using System.ComponentModel.DataAnnotations;

namespace WebApplicationPods.ViewModels
{
    public class ForgotPasswordViewModel
    {
        [Required, EmailAddress, StringLength(254)]
        public string Email { get; set; } = string.Empty;
    }
}
