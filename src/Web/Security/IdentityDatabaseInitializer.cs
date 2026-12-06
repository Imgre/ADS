using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Web.Security;

public sealed class IdentityDatabaseInitializer(
    AuthDbContext database,
    RoleManager<IdentityRole> roleManager,
    UserManager<IdentityUser> userManager,
    IConfiguration configuration,
    ILogger<IdentityDatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.Database.EnsureCreatedAsync(cancellationToken);

        foreach (var roleName in AppRoles.All)
        {
            if (await roleManager.RoleExistsAsync(roleName))
                continue;

            var result = await roleManager.CreateAsync(new IdentityRole(roleName));
            EnsureSucceeded(result, $"Unable to create role '{roleName}'.");
        }

        await EnsureConfiguredUserAsync("Admin", AppRoles.Administrator, cancellationToken);
        await EnsureConfiguredUserAsync("Dispatcher", AppRoles.Dispatcher, cancellationToken);
        await EnsureConfiguredUserAsync("Observer", AppRoles.Observer, cancellationToken);

        var administrators = await userManager.GetUsersInRoleAsync(AppRoles.Administrator);
        if (administrators.Count == 0)
        {
            throw new InvalidOperationException(
                "No administrator account exists. Configure BootstrapUsers__Admin__Username and " +
                "BootstrapUsers__Admin__Password before the first start. The password must meet " +
                "the configured complexity requirements.");
        }

        logger.LogInformation("Authentication database is ready. Registered roles: {Roles}.",
            string.Join(", ", AppRoles.All));
    }

    private async Task EnsureConfiguredUserAsync(
        string section,
        string role,
        CancellationToken cancellationToken)
    {
        var username = configuration[$"BootstrapUsers:{section}:Username"]?.Trim();
        var password = configuration[$"BootstrapUsers:{section}:Password"];

        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrEmpty(password))
            return;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException(
                $"Both BootstrapUsers__{section}__Username and BootstrapUsers__{section}__Password " +
                "must be set together.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var user = await userManager.FindByNameAsync(username);
        if (user is null)
        {
            user = new IdentityUser
            {
                UserName = username,
                EmailConfirmed = false,
                LockoutEnabled = true
            };

            var createResult = await userManager.CreateAsync(user, password);
            EnsureSucceeded(createResult,
                $"Unable to create bootstrap account '{username}'. Check the password policy and username.");
            logger.LogWarning("Created bootstrap account {Username} with role {Role}.", username, role);
        }

        if (!await userManager.IsInRoleAsync(user, role))
        {
            var roleResult = await userManager.AddToRoleAsync(user, role);
            EnsureSucceeded(roleResult, $"Unable to assign role '{role}' to bootstrap account '{username}'.");
        }
    }

    private static void EnsureSucceeded(IdentityResult result, string message)
    {
        if (result.Succeeded)
            return;

        var errors = string.Join("; ", result.Errors.Select(error => $"{error.Code}: {error.Description}"));
        throw new InvalidOperationException($"{message} {errors}");
    }
}
