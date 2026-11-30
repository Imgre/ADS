using Web.Data;
using Web.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllersWithViews(options =>
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<DbInitializer>();
builder.Services.AddSingleton<DispatchRepository>();
builder.Services.AddSingleton<AnalyticsRepository>();
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("AnalyticsApi:StartLocalProcess"))
    builder.Services.AddHostedService<LocalAnalyticsProcess>();

builder.Services.AddHttpClient<AnalyticsApiClient>(client =>
{
    var baseUrl = builder.Configuration["AnalyticsApi:BaseUrl"] ?? "http://127.0.0.1:8000";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("AnalyticsApi:TimeoutSeconds", 30));
});

var app = builder.Build();
app.Services.GetRequiredService<DbInitializer>().Initialize();
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Home/Error");

app.UseStaticFiles();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
app.Run();
