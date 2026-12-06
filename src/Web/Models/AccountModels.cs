using System.ComponentModel.DataAnnotations;

namespace Web.Models;

public sealed class LoginInput
{
    [Required(ErrorMessage = "Укажите имя пользователя.")]
    [StringLength(64)]
    public string Username { get; set; } = "";

    [Required(ErrorMessage = "Укажите пароль.")]
    [DataType(DataType.Password)]
    [StringLength(256)]
    public string Password { get; set; } = "";

    public bool RememberMe { get; set; }
}

public sealed class LoginPage
{
    public LoginInput Input { get; set; } = new();
    public string? ReturnUrl { get; set; }
}
