using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using Khylo.Api.Middleware;
using Khylo.Common.Api;
using Khylo.Common.Net;
using Khylo.Controller.Configuration;
using Khylo.Controller.Extensions;
using Khylo.Database.Implementations;
using Khylo.LiveTv.Extensions;
using Khylo.LiveTv.Recordings;
using Khylo.MediaEncoding.Hls.Extensions;
using Khylo.Networking;
using Khylo.Networking.HappyEyeballs;
using Khylo.Server.Core.EntryPoints;
using Khylo.Server.Core.Localization;
using Khylo.Server.Extensions;
using Khylo.Server.HealthChecks;
using Khylo.Server.Implementations.Extensions;
using Khylo.Server.Implementations.Users;
using Khylo.XbmcMetadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;
using Prometheus;

namespace Khylo.Server
{
    /// <summary>
    /// Startup configuration for the Kestrel webhost.
    /// </summary>
    public class Startup
    {
        private readonly CoreAppHost _serverApplicationHost;
        private readonly IConfiguration _configuration;
        private readonly IServerConfigurationManager _serverConfigurationManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="Startup" /> class.
        /// </summary>
        /// <param name="appHost">The server application host.</param>
        /// <param name="configuration">The used Configuration.</param>
        public Startup(CoreAppHost appHost, IConfiguration configuration)
        {
            _serverApplicationHost = appHost;
            _configuration = configuration;
            _serverConfigurationManager = appHost.ConfigurationManager;
        }

        /// <summary>
        /// Configures the service collection for the webhost.
        /// </summary>
        /// <param name="services">The service collection.</param>
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddResponseCompression();
            services.AddHttpContextAccessor();
            services.AddHttpsRedirection(options =>
            {
                options.HttpsPort = _serverApplicationHost.HttpsPort;
            });

            services.AddKhyloApi(_serverApplicationHost.GetApiPluginAssemblies(), _serverConfigurationManager.GetNetworkConfiguration());
            services.AddKhyloDbContext(_serverApplicationHost.ConfigurationManager, _configuration);
            services.AddKhyloApiSwagger();

            // configure custom legacy authentication
            services.AddCustomAuthentication();

            services.AddKhyloApiAuthorization();

            var productHeader = new ProductInfoHeaderValue(
                _serverApplicationHost.Name.Replace(' ', '-'),
                _serverApplicationHost.ApplicationVersionString);
            var acceptJsonHeader = new MediaTypeWithQualityHeaderValue(MediaTypeNames.Application.Json, 1.0);
            var acceptXmlHeader = new MediaTypeWithQualityHeaderValue(MediaTypeNames.Application.Xml, 0.9);
            var acceptAnyHeader = new MediaTypeWithQualityHeaderValue("*/*", 0.8);
            Func<IServiceProvider, HttpMessageHandler> eyeballsHttpClientHandlerDelegate = (_) => new SocketsHttpHandler()
            {
                AutomaticDecompression = DecompressionMethods.All,
                RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
                ConnectCallback = HttpClientExtension.OnConnect
            };

            Func<IServiceProvider, HttpMessageHandler> defaultHttpClientHandlerDelegate = (_) => new SocketsHttpHandler()
            {
                AutomaticDecompression = DecompressionMethods.All,
                RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8
            };

            services.AddHttpClient(NamedClient.Default, c =>
                {
                    c.DefaultRequestHeaders.UserAgent.Add(productHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptJsonHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptXmlHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptAnyHeader);
                })
                .ConfigurePrimaryHttpMessageHandler(eyeballsHttpClientHandlerDelegate);

            services.AddHttpClient(NamedClient.MusicBrainz, c =>
                {
                    c.DefaultRequestHeaders.UserAgent.Add(productHeader);
                    if (!string.IsNullOrEmpty(_serverApplicationHost.ApplicationUserAgentAddress))
                    {
                        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue($"({_serverApplicationHost.ApplicationUserAgentAddress})"));
                    }

                    c.DefaultRequestHeaders.Accept.Add(acceptXmlHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptAnyHeader);
                })
                .ConfigurePrimaryHttpMessageHandler(eyeballsHttpClientHandlerDelegate);

            services.AddHttpClient(NamedClient.DirectIp, c =>
                {
                    c.DefaultRequestHeaders.UserAgent.Add(productHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptJsonHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptXmlHeader);
                    c.DefaultRequestHeaders.Accept.Add(acceptAnyHeader);
                })
                .ConfigurePrimaryHttpMessageHandler(defaultHttpClientHandlerDelegate);

            services.AddHealthChecks()
                .AddCheck<DbContextFactoryHealthCheck<KhyloDbContext>>(nameof(KhyloDbContext));

            services.AddHlsPlaylistGenerator();
            services.AddLiveTvServices();

            var serverUICulture = _serverConfigurationManager.Configuration.UICulture;
            if (string.IsNullOrEmpty(serverUICulture))
            {
                serverUICulture = "en-US";
            }

            CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(serverUICulture);

            services.Configure<RequestLocalizationOptions>(options =>
            {
                var supportedUICultures = LocalizationManager.GetSupportedUICultures();
                options.SupportedCultures = supportedUICultures;
                options.SupportedUICultures = supportedUICultures;
                options.DefaultRequestCulture = new RequestCulture(serverUICulture);
                options.ApplyCurrentCultureToResponseHeaders = true;
                options.FallBackToParentCultures = true;
                options.FallBackToParentUICultures = true;
            });

            services.AddHostedService<RecordingsHost>();
            services.AddHostedService<AutoDiscoveryHost>();
            services.AddHostedService<NfoUserDataSaver>();
            services.AddHostedService<LibraryChangedNotifier>();
            services.AddHostedService<UserDataChangeNotifier>();
            services.AddHostedService<RecordingNotifier>();
            services.AddHostedService<DeviceAccessHost>();
            services.AddHostedService<Khylo.Server.Core.Library.MusicEnrichmentWorker>();
            services.AddHostedService<Khylo.Server.Core.Library.StorageMonitor>();
            services.AddHostedService<Khylo.Server.Core.Library.PodcastEpisodeExaminer>();
            services.AddSingleton<Khylo.Server.Core.Library.NotificationInbox>();
            services.AddSingleton<Khylo.Controller.Library.INotificationInbox>(sp => sp.GetRequiredService<Khylo.Server.Core.Library.NotificationInbox>());
            services.AddHostedService(sp => sp.GetRequiredService<Khylo.Server.Core.Library.NotificationInbox>());
            // "Forgot password" by approval (Docs/SIGN_IN.md): the requests waiting for their code to be typed, in memory only
            services.AddSingleton<Khylo.Controller.Authentication.IPasswordResetRequests, Khylo.Server.Core.PasswordReset.PasswordResetRequests>();
            services.AddSingleton<Khylo.Server.Core.Mirroring.MirrorService>();
            services.AddSingleton<Khylo.Controller.Mirroring.IMirrorService>(sp => sp.GetRequiredService<Khylo.Server.Core.Mirroring.MirrorService>());
            services.AddHostedService(sp => sp.GetRequiredService<Khylo.Server.Core.Mirroring.MirrorService>());
            services.AddSingleton<Khylo.Server.Core.Listening.ListeningStore>();
            services.AddSingleton<Khylo.Controller.Listening.IListeningHistory>(sp => sp.GetRequiredService<Khylo.Server.Core.Listening.ListeningStore>());
            services.AddSingleton<Khylo.Server.Core.Listening.ListeningReports>();
            services.AddSingleton<Khylo.Controller.Listening.IListeningReports>(sp => sp.GetRequiredService<Khylo.Server.Core.Listening.ListeningReports>());
            services.AddHostedService<Khylo.Server.Core.Listening.ListeningRecorder>();
            services.AddSingleton<Khylo.Server.Core.Listening.InsightsStore>();
            services.AddHostedService<Khylo.Server.Core.Listening.InsightsSampler>();
            services.AddSingleton<Khylo.Server.Core.Listening.ListeningInsights>();
            services.AddSingleton<Khylo.Controller.Listening.IListeningInsights>(sp => sp.GetRequiredService<Khylo.Server.Core.Listening.ListeningInsights>());
            services.AddSingleton<Khylo.Server.Core.Updates.KhyloUpdateService>();
            services.AddSingleton<Khylo.Controller.Updates.IKhyloUpdateService>(sp => sp.GetRequiredService<Khylo.Server.Core.Updates.KhyloUpdateService>());
            services.AddHostedService(sp => sp.GetRequiredService<Khylo.Server.Core.Updates.KhyloUpdateService>());
            services.AddSingleton<Khylo.Server.Core.Library.NetworkShareManager>();
            services.AddSingleton<Khylo.Controller.Library.INetworkShareManager>(sp => sp.GetRequiredService<Khylo.Server.Core.Library.NetworkShareManager>());
            services.AddHostedService(sp => sp.GetRequiredService<Khylo.Server.Core.Library.NetworkShareManager>());
        }

        /// <summary>
        /// Configures the app builder for the webhost.
        /// </summary>
        /// <param name="app">The application builder.</param>
        /// <param name="env">The webhost environment.</param>
        /// <param name="appConfig">The application config.</param>
        public void Configure(
            IApplicationBuilder app,
            IWebHostEnvironment env,
            IConfiguration appConfig)
        {
            app.UseBaseUrlRedirection();

            // Wrap rest of configuration so everything only listens on BaseUrl.
            var config = _serverConfigurationManager.GetNetworkConfiguration();
            app.Map(config.BaseUrl, mainApp =>
            {
                if (env.IsDevelopment())
                {
                    mainApp.UseDeveloperExceptionPage();
                }

                mainApp.UseMiddleware<Khylo.Server.Middleware.SecurityHeadersMiddleware>();
                mainApp.UseMiddleware<Khylo.Server.Middleware.KhyloClientOnlyMiddleware>();
                mainApp.UseForwardedHeaders();
                mainApp.UseMiddleware<Khylo.Server.Middleware.KhyloWebAddressMiddleware>();
                mainApp.UseMiddleware<ExceptionMiddleware>();

                mainApp.UseMiddleware<ResponseTimeMiddleware>();

                mainApp.UseWebSockets();

                mainApp.UseResponseCompression();

                mainApp.UseCors();

                mainApp.UseRequestLocalization();

                if (config.RequireHttps && _serverApplicationHost.ListenWithHttps)
                {
                    mainApp.UseHttpsRedirection();
                }

                if (appConfig.HostWebClient())
                {
                    var extensionProvider = new FileExtensionContentTypeProvider();

                    // subtitles octopus requires .data, .mem files.
                    extensionProvider.Mappings.Add(".data", MediaTypeNames.Application.Octet);
                    extensionProvider.Mappings.Add(".mem", MediaTypeNames.Application.Octet);
                    mainApp.UseDefaultFiles(new DefaultFilesOptions
                    {
                        FileProvider = new PhysicalFileProvider(_serverConfigurationManager.ApplicationPaths.WebPath),
                        RequestPath = "/web"
                    });
                    mainApp.UseStaticFiles(new StaticFileOptions
                    {
                        FileProvider = new PhysicalFileProvider(_serverConfigurationManager.ApplicationPaths.WebPath),
                        RequestPath = "/web",
                        ContentTypeProvider = extensionProvider,
                        OnPrepareResponse = (context) =>
                        {
                            if (Path.GetFileName(context.File.Name).Equals("index.html", StringComparison.Ordinal))
                            {
                                context.Context.Response.Headers.CacheControl = new StringValues("no-cache");
                            }
                        }
                    });

                    mainApp.UseRobotsRedirection();
                }

                mainApp.UseStaticFiles();
                mainApp.UseAuthentication();
                mainApp.UseKhyloApiSwagger(_serverConfigurationManager);
                mainApp.UseQueryStringDecoding();
                mainApp.UseRouting();
                mainApp.UseAuthorization();

                mainApp.UseIPBasedAccessValidation();
                mainApp.UseWebSocketHandler();
                mainApp.UseServerStartupMessage();

                if (_serverConfigurationManager.Configuration.EnableMetrics)
                {
                    // Must be registered after any middleware that could change HTTP response codes or the data will be bad
                    mainApp.UseHttpMetrics();
                }

                mainApp.UseEndpoints(endpoints =>
                {
                    endpoints.MapControllers();
                    if (_serverConfigurationManager.Configuration.EnableMetrics)
                    {
                        endpoints.MapMetrics().RequireAuthorization(Policies.RequiresElevation);
                    }

                    endpoints.MapHealthChecks("/health");
                });
            });
        }
    }
}
