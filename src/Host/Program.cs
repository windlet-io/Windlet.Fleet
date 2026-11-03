using Adapter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Host
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            Console.Title = "Windlet.Fleet";
            using var host = CreateHostBuilder(args).Build();
            var logger = host.Services.GetRequiredService<ILogger<Program>>();
            try
            {
                await host.RunAsync();
            }
            catch (Exception e)
            {
                logger.LogError(e, "Stopped program because of exception ");
                throw;
            }
        }

        public static IHostBuilder CreateHostBuilder(string[] args)
        {
            IConfiguration configuration = BuildConfig();

            return Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder(args)
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.AddSimpleConsole(options =>
                    {
                        options.SingleLine = true;
                        options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
                        options.IncludeScopes = true;
                    });
                    logging.AddShippedLogs();
                    logging.AddFilter("Microsoft.*", LogLevel.Error);
                    logging.AddFilter("System.Net.Http.*", LogLevel.Error);
                })
                .ConfigureServices((hostContext, services) =>
                {
                    var settings = configuration.Get<Settings>() ?? new Settings();
                    services.AddSingleton(settings);
                    services.AddSingleton(configuration);
                    services.AddSingleton<Application>();
                    var factory = new ConnectionFactory() { Uri = new Uri(settings.BUS_LINK) };
                    services.AddSingleton<IConnectionFactory>(factory);
                    services.AddHostedService(e => e.GetRequiredService<Application>());
                });
        }

        /// <summary>appsettings.json, then appsettings.{environment}.json (Development ships the placeholders), then the environment, which wins.</summary>
        private static IConfigurationRoot BuildConfig()
        {
            var env = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
            var builder = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                .AddJsonFile($"appsettings.{env}.json", optional: true, reloadOnChange: false)
                .AddEnvironmentVariables();
            return builder.Build();
        }
    }
}
