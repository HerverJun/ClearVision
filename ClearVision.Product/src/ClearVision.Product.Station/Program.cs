using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Infrastructure.DependencyInjection;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IConfigurationService = ClearVision.Product.Core.Interfaces.IConfigurationService;

namespace ClearVision.Product.Station;

internal static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    [STAThread]
    private static void Main()
    {
        ConfigureNativeAndManagedAssemblyResolution();

        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        UI.StationTheme.InitializeApplication();
        System.Windows.Forms.Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        using var singleInstanceMutex = TryAcquireSingleInstanceMutex();
        if (singleInstanceMutex == null)
        {
            MessageBox.Show(
                "ClearVision 工作站已在运行，请勿重复启动。",
                "ClearVision 工作站",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        using var host = BuildHost();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("StationStartup");
        RegisterGlobalExceptionHandlers(logger);

        var settingsStore = host.Services.GetRequiredService<StationLocalSettingsStore>();
        UI.StationTheme.ApplyTheme(settingsStore.Current.Theme);
        settingsStore.MarkStartup();
        host.Services.GetRequiredService<StationHardwareSettingsService>()
            .ApplyCurrentAsync()
            .GetAwaiter()
            .GetResult();

        try
        {
            host.StartAsync().GetAwaiter().GetResult();
            host.Services.GetRequiredService<Sync.StationSyncSettingsStore>().StartWatchingExternalChanges();
            MarkStationSyncSettingsApplied();
            System.Windows.Forms.Application.Run(host.Services.GetRequiredService<MainForm>());
            settingsStore.MarkCleanExit();
        }
        finally
        {
            try
            {
                host.StopAsync().GetAwaiter().GetResult();
            }
            finally
            {
                var communicationLifecycle = host.Services.GetService<ICommunicationLifecycleCoordinator>();
                if (communicationLifecycle != null)
                {
                    communicationLifecycle.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }

                if (host is IAsyncDisposable asyncHost)
                {
                    asyncHost.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
        }
    }

    internal static IHost BuildHost(bool validateScopes = false, string? localAppDataRoot = null)
    {
        var syncSettingsPath = StationSettingsPaths.GetStationSyncSettingsPath(localAppDataRoot);
        var projectVariableStatesPath = StationSettingsPaths.GetStationProjectVariableStatesPath(localAppDataRoot);
        var stationConfigPath = ResolveStationHardwareConfigPath(localAppDataRoot);

        var builder = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddJsonFile(
                    syncSettingsPath,
                    optional: true,
                    reloadOnChange: false);
            })
            .ConfigureLogging((context, logging) =>
            {
                var syncOptions = context.Configuration
                    .GetSection(Sync.StationSyncOptions.SectionName)
                    .Get<Sync.StationSyncOptions>() ?? new Sync.StationSyncOptions();
                var logDirectory = string.IsNullOrWhiteSpace(localAppDataRoot)
                    ? syncOptions.ResolvedLogDirectory
                    : Path.Combine(localAppDataRoot, StationSettingsPaths.StationAppDataDirectoryName, "logs");
                logging.AddProvider(new StationFileLoggerProvider(logDirectory));
            })
            .ConfigureServices((context, services) =>
            {
                services.AddVisionRuntimeCoreServices();
                services.Configure<HttpResourceBrokerOptions>(
                    context.Configuration.GetSection(HttpResourceBrokerOptions.ConfigurationSection));
                services.AddSingleton<RuntimePackageValidator>();
                services.AddSingleton<RuntimePackageLoader>();
                services.AddSingleton<RuntimeResultNormalizer>();
                services.AddSingleton<IProjectVariableStateStore>(_ => new JsonFileProjectVariableStateStore(
                    projectVariableStatesPath));
                services.AddSingleton<RuntimeHost>();
                services.AddSingleton<IConfigurationService>(sp => new JsonConfigurationService(
                    sp.GetRequiredService<ILogger<JsonConfigurationService>>(),
                    stationConfigPath));
                services.AddSingleton<ICommunicationProfileService, CommunicationProfileService>();
                services.AddSingleton<StationHardwareSettingsService>();
                services.AddSingleton<StationLocalSettingsStore>();
                services.AddSingleton<StationSiteProfileStore>();
                services.Configure<Sync.StationSyncOptions>(context.Configuration.GetSection(Sync.StationSyncOptions.SectionName));
                services.AddSingleton<Sync.StationSyncSettingsStore>();
                services.AddHttpClient(Sync.StationStudioConnectionTester.HttpClientName, client =>
                    {
                        client.Timeout = Sync.StationStudioConnectionTester.DefaultTimeout;
                    })
                    .ConfigurePrimaryHttpMessageHandler(Sync.StationStudioConnectionTester.CreateHttpMessageHandler);
                services.AddHttpClient(Sync.StationPackageDeploymentService.HttpClientName, client =>
                    {
                        client.Timeout = Sync.StationPackageDeploymentService.DefaultDownloadTimeout;
                    })
                    .ConfigurePrimaryHttpMessageHandler(Sync.StationPackageDeploymentService.CreateHttpMessageHandler);
                services.AddSingleton<Sync.StationStudioConnectionTester>();
                services.AddSingleton<Sync.StationIdentityResolver>();
                services.AddSingleton<Sync.StationSpoolStore>();
                services.AddSingleton<Sync.StationCommandResultSpoolStore>();
                services.AddSingleton<Sync.StationCommandExecutionJournalStore>();
                services.AddSingleton<Sync.StationHubClient>();
                services.AddSingleton<Sync.StationPackageDeploymentService>();
                services.AddSingleton<Sync.StationLogRelayService>();
                services.AddHostedService<Sync.StationSyncHostedService>();
                services.AddSingleton<MainForm>();
            });

        if (validateScopes)
        {
            builder.UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            });
        }

        return builder.Build();
    }

    internal static string ResolveStationHardwareConfigPath(string? localAppDataRoot = null, string? legacyBaseDirectory = null)
    {
        return StationHardwareSettingsService.ResolveHardwareConfigPath(localAppDataRoot, legacyBaseDirectory);
    }

    private static void ConfigureNativeAndManagedAssemblyResolution()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            var assemblyName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                return null;
            }

            var candidatePath = Path.Combine(AppContext.BaseDirectory, assemblyName + ".dll");
            if (!File.Exists(candidatePath))
            {
                return null;
            }

            try
            {
                return Assembly.LoadFrom(candidatePath);
            }
            catch
            {
                return null;
            }
        };

        if (OperatingSystem.IsWindows())
        {
            try
            {
                SetDllDirectory(AppContext.BaseDirectory);
            }
            catch
            {
            }
        }
    }

    private static Mutex? TryAcquireSingleInstanceMutex()
    {
        var scopePath = Path.GetFullPath(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                StationSettingsPaths.StationAppDataDirectoryName));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopePath.ToUpperInvariant())))[..16];
        var mutexName = $@"Local\ClearVision.Product.Station.SingleInstance.{hash}";
        var mutex = new Mutex(initiallyOwned: true, name: mutexName, out var createdNew);
        if (createdNew)
        {
            return mutex;
        }

        mutex.Dispose();
        return null;
    }

    private static void RegisterGlobalExceptionHandlers(ILogger logger)
    {
        System.Windows.Forms.Application.ThreadException += (_, e) =>
        {
            logger.LogError(e.Exception, "Unhandled UI thread exception in ClearVision Station.");
            MessageBox.Show(
                $"界面线程发生未处理异常：{e.Exception.Message}",
                "ClearVision 工作站错误",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            logger.LogCritical(ex, "Unhandled non-UI exception in ClearVision Station. IsTerminating={IsTerminating}", e.IsTerminating);
        };
    }

    private static void MarkStationSyncSettingsApplied()
    {
        var markerPath = StationSettingsPaths.GetStationSyncSettingsAppliedMarkerPath();
        var directory = Path.GetDirectoryName(markerPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(markerPath, DateTimeOffset.UtcNow.ToString("O"));
    }
}
