namespace Web.Security;

public static class AppRoles
{
    public const string Observer = "Observer";
    public const string Dispatcher = "Dispatcher";
    public const string Administrator = "Administrator";

    public static readonly string[] All = [Observer, Dispatcher, Administrator];
}

public static class AppPolicies
{
    public const string CanDispatch = "CanDispatch";
    public const string AdministratorOnly = "AdministratorOnly";
}
