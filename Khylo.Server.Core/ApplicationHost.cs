#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Khylo.Api.Helpers;
using Khylo.Common;
using Khylo.Common.Configuration;
using Khylo.Common.Events;
using Khylo.Common.Net;
using Khylo.Common.Plugins;
using Khylo.Common.Updates;
using Khylo.Controller;
using Khylo.Controller.Channels;
using Khylo.Controller.Chapters;
using Khylo.Controller.ClientEvent;
using Khylo.Controller.Collections;
using Khylo.Controller.Configuration;
using Khylo.Controller.Drawing;
using Khylo.Controller.Dto;
using Khylo.Controller.Entities;
using Khylo.Controller.Entities.TV;
using Khylo.Controller.Invitations;
using Khylo.Controller.IO;
using Khylo.Controller.Library;
using Khylo.Controller.LibraryTaskScheduler;
using Khylo.Controller.LiveChannels;
using Khylo.Controller.LiveTv;
using Khylo.Controller.Lyrics;
using Khylo.Controller.MediaEncoding;
using Khylo.Controller.MediaSegments;
using Khylo.Controller.Net;
using Khylo.Controller.Persistence;
using Khylo.Controller.Playlists;
using Khylo.Controller.Providers;
using Khylo.Controller.QuickConnect;
using Khylo.Controller.Resolvers;
using Khylo.Controller.Session;
using Khylo.Controller.Sorting;
using Khylo.Controller.Subtitles;
using Khylo.Controller.SyncPlay;
using Khylo.Controller.TV;
using Khylo.Controller.Webhooks;
using Khylo.Data;
using Khylo.Database.Implementations.Enums;
using Khylo.Drawing;
using Khylo.LocalMetadata.Savers;
using Khylo.MediaEncoding.BdInfo;
using Khylo.MediaEncoding.Hls.Playlist;
using Khylo.MediaEncoding.Subtitles;
using Khylo.MediaEncoding.Transcoding;
using Khylo.Model.Cryptography;
using Khylo.Model.Globalization;
using Khylo.Model.IO;
using Khylo.Model.MediaInfo;
using Khylo.Model.Net;
using Khylo.Model.Serialization;
using Khylo.Model.System;
using Khylo.Model.Tasks;
using Khylo.Naming.Common;
using Khylo.Naming.Video;
using Khylo.Networking.Manager;
using Khylo.Networking.Udp;
using Khylo.Photos;
using Khylo.Providers.Books;
using Khylo.Providers.Books.ComicBookInfo;
using Khylo.Providers.Books.ComicInfo;
using Khylo.Providers.Lyric;
using Khylo.Providers.Manager;
using Khylo.Providers.Plugins.ListenBrainz;
using Khylo.Providers.Plugins.ListenBrainz.Api;
using Khylo.Providers.Plugins.Tmdb;
using Khylo.Providers.Plugins.Tmdb.Movies;
using Khylo.Providers.Plugins.Tmdb.TV;
using Khylo.Providers.Subtitles;
using Khylo.Server.Core.Chapters;
using Khylo.Server.Core.Collections;
using Khylo.Server.Core.Configuration;
using Khylo.Server.Core.Cryptography;
using Khylo.Server.Core.Data;
using Khylo.Server.Core.Devices;
using Khylo.Server.Core.Dto;
using Khylo.Server.Core.HttpServer.Security;
using Khylo.Server.Core.IO;
using Khylo.Server.Core.Library;
using Khylo.Server.Core.Library.Search;
using Khylo.Server.Core.Library.SimilarItems;
using Khylo.Server.Core.Localization;
using Khylo.Server.Core.Playlists;
using Khylo.Server.Core.Plugins;
using Khylo.Server.Core.QuickConnect;
using Khylo.Server.Core.ScheduledTasks;
using Khylo.Server.Core.Serialization;
using Khylo.Server.Core.Session;
using Khylo.Server.Core.SyncPlay;
using Khylo.Server.Core.TV;
using Khylo.Server.Core.Updates;
using Khylo.Server.Implementations.FullSystemBackup;
using Khylo.Server.Implementations.Invitations;
using Khylo.Server.Implementations.Item;
using Khylo.Server.Implementations.LiveChannels;
using Khylo.Server.Implementations.MediaSegments;
using Khylo.Server.Implementations.SystemBackupService;
using Khylo.Server.Implementations.Webhooks;
using Khylo.XbmcMetadata.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prometheus.DotNetRuntime;
using static Khylo.Controller.Extensions.ConfigurationExtensions;
using IConfigurationManager = Khylo.Common.Configuration.IConfigurationManager;
using WebSocketManager = Khylo.Server.Core.HttpServer.WebSocketManager;

namespace Khylo.Server.Core
{
    /// <summary>
    /// Class CompositionRoot.
    /// </summary>
    public abstract class ApplicationHost : IServerApplicationHost, IDisposable
    {
        /// <summary>
        /// The disposable parts.
        /// </summary>
        private readonly ConcurrentBag<IDisposable> _disposableParts = new();
        private readonly DeviceId _deviceId;

        private readonly IConfiguration _startupConfig;
        private readonly IXmlSerializer _xmlSerializer;
        private readonly IStartupOptions _startupOptions;
        private readonly PluginManager _pluginManager;

        private List<Type> _creatingInstances;

        /// <summary>
        /// Gets or sets all concrete types.
        /// </summary>
        /// <value>All concrete types.</value>
        private Type[] _allConcreteTypes;

        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="ApplicationHost"/> class.
        /// </summary>
        /// <param name="applicationPaths">Instance of the <see cref="IServerApplicationPaths"/> interface.</param>
        /// <param name="loggerFactory">Instance of the <see cref="ILoggerFactory"/> interface.</param>
        /// <param name="options">Instance of the <see cref="IStartupOptions"/> interface.</param>
        /// <param name="startupConfig">The <see cref="IConfiguration" /> interface.</param>
        protected ApplicationHost(
            IServerApplicationPaths applicationPaths,
            ILoggerFactory loggerFactory,
            IStartupOptions options,
            IConfiguration startupConfig)
        {
            ApplicationPaths = applicationPaths;
            LoggerFactory = loggerFactory;
            _startupOptions = options;
            _startupConfig = startupConfig;

            Logger = LoggerFactory.CreateLogger<ApplicationHost>();
            _deviceId = new DeviceId(ApplicationPaths, LoggerFactory.CreateLogger<DeviceId>());

            ApplicationVersion = typeof(ApplicationHost).Assembly.GetName().Version;
            ApplicationVersionString = Khylo.Common.KhyloBuildInfo.Number;
            ApplicationUserAgent = Name.Replace(' ', '-') + "/" + ApplicationVersionString;

            _xmlSerializer = new MyXmlSerializer();
            ConfigurationManager = new ServerConfigurationManager(ApplicationPaths, LoggerFactory, _xmlSerializer);
            _pluginManager = new PluginManager(
                LoggerFactory.CreateLogger<PluginManager>(),
                this,
                ConfigurationManager.Configuration,
                ApplicationPaths.PluginsPath,
                ApplicationVersion);
        }

        /// <summary>
        /// Occurs when [has pending restart changed].
        /// </summary>
        public event EventHandler HasPendingRestartChanged;

        /// <summary>
        /// Gets the value of the PublishedServerUrl setting.
        /// </summary>
        private string PublishedServerUrl => _startupConfig[AddressOverrideKey];

        public bool CoreStartupHasCompleted { get; private set; }

        /// <summary>
        /// Gets the <see cref="INetworkManager"/> singleton instance.
        /// </summary>
        public INetworkManager NetManager { get; private set; }

        /// <inheritdoc />
        public bool HasPendingRestart { get; private set; }

        /// <inheritdoc />
        public bool ShouldRestart { get; set; }

        /// <summary>
        /// Gets the logger.
        /// </summary>
        protected ILogger<ApplicationHost> Logger { get; }

        /// <summary>
        /// Gets the logger factory.
        /// </summary>
        protected ILoggerFactory LoggerFactory { get; }

        /// <summary>
        /// Gets the application paths.
        /// </summary>
        /// <value>The application paths.</value>
        protected IServerApplicationPaths ApplicationPaths { get; }

        /// <summary>
        /// Gets the configuration manager.
        /// </summary>
        /// <value>The configuration manager.</value>
        public ServerConfigurationManager ConfigurationManager { get; }

        /// <summary>
        /// Gets or sets the service provider.
        /// </summary>
        public IServiceProvider ServiceProvider { get; set; }

        /// <summary>
        /// Gets the http port for the webhost.
        /// </summary>
        public int HttpPort { get; private set; }

        /// <summary>
        /// Gets the https port for the webhost.
        /// </summary>
        public int HttpsPort { get; private set; }

        /// <inheritdoc />
        public Version ApplicationVersion { get; }

        /// <inheritdoc />
        public string ApplicationVersionString { get; }

        /// <summary>
        /// Gets the current application user agent.
        /// </summary>
        /// <value>The application user agent.</value>
        public string ApplicationUserAgent { get; }

        /// <summary>
        /// Gets the email address for use within a comment section of a user agent field.
        /// Presently used to provide contact information to MusicBrainz service.
        /// </summary>
        public string ApplicationUserAgentAddress => string.Empty;

        /// <summary>
        /// Gets the current application name.
        /// </summary>
        /// <value>The application name.</value>
        public string ApplicationProductName { get; } = FileVersionInfo.GetVersionInfo(Assembly.GetEntryAssembly().Location).ProductName;

        public string SystemId => _deviceId.Value;

        /// <inheritdoc/>
        public string Name => ApplicationProductName;

        private string CertificatePath { get; set; }

        public X509Certificate2 Certificate { get; private set; }

        /// <summary>
        /// Gets the certificates that came with the server's own, to send along with it.
        /// </summary>
        public X509Certificate2Collection CertificateChain { get; private set; }

        /// <inheritdoc/>
        public bool ListenWithHttps => Certificate is not null && ConfigurationManager.GetNetworkConfiguration().EnableHttps;

        public string FriendlyName =>
            string.IsNullOrEmpty(ConfigurationManager.Configuration.ServerName)
                ? Environment.MachineName
                : ConfigurationManager.Configuration.ServerName;

        public string RestoreBackupPath { get; set; }

        public string ExpandVirtualPath(string path)
        {
            if (path is null)
            {
                return null;
            }

            var appPaths = ApplicationPaths;

            return path.Replace(appPaths.VirtualDataPath, appPaths.DataPath, StringComparison.OrdinalIgnoreCase)
                .Replace(appPaths.VirtualInternalMetadataPath, appPaths.InternalMetadataPath, StringComparison.OrdinalIgnoreCase);
        }

        public string ReverseVirtualPath(string path)
        {
            var appPaths = ApplicationPaths;

            return path.Replace(appPaths.DataPath, appPaths.VirtualDataPath, StringComparison.OrdinalIgnoreCase)
                .Replace(appPaths.InternalMetadataPath, appPaths.VirtualInternalMetadataPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Creates the instance safe.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns>System.Object.</returns>
        protected object CreateInstanceSafe(Type type)
        {
            _creatingInstances ??= new List<Type>();

            if (_creatingInstances.Contains(type))
            {
                Logger.LogError("DI Loop detected in the attempted creation of {Type}", type.FullName);
                foreach (var entry in _creatingInstances)
                {
                    Logger.LogError("Called from: {TypeName}", entry.FullName);
                }

                _pluginManager.FailPlugin(type.Assembly);

                throw new TypeLoadException("DI Loop detected");
            }

            try
            {
                _creatingInstances.Add(type);
                Logger.LogDebug("Creating instance of {Type}", type);
                return ServiceProvider is null
                    ? Activator.CreateInstance(type)
                    : ActivatorUtilities.CreateInstance(ServiceProvider, type);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Error creating {Type}", type);
                // If this is a plugin fail it.
                _pluginManager.FailPlugin(type.Assembly);
                return null;
            }
            finally
            {
                _creatingInstances.Remove(type);
            }
        }

        /// <summary>
        /// Resolves this instance.
        /// </summary>
        /// <typeparam name="T">The type.</typeparam>
        /// <returns>``0.</returns>
        public T Resolve<T>() => ServiceProvider.GetService<T>();

        /// <inheritdoc/>
        public IEnumerable<Type> GetExportTypes<T>()
        {
            var currentType = typeof(T);
            var numberOfConcreteTypes = _allConcreteTypes.Length;
            for (var i = 0; i < numberOfConcreteTypes; i++)
            {
                var type = _allConcreteTypes[i];
                if (currentType.IsAssignableFrom(type))
                {
                    yield return type;
                }
            }
        }

        /// <inheritdoc />
        public IReadOnlyCollection<T> GetExports<T>(bool manageLifetime = true)
        {
            // Convert to list so this isn't executed for each iteration
            var parts = GetExportTypes<T>()
                .Select(CreateInstanceSafe)
                .Where(i => i is not null)
                .Cast<T>()
                .ToList();

            if (manageLifetime)
            {
                foreach (var part in parts.OfType<IDisposable>())
                {
                    _disposableParts.Add(part);
                }
            }

            return parts;
        }

        /// <inheritdoc />
        public IReadOnlyCollection<T> GetExports<T>(CreationDelegateFactory defaultFunc, bool manageLifetime = true)
        {
            // Convert to list so this isn't executed for each iteration
            var parts = GetExportTypes<T>()
                .Select(i => defaultFunc(i))
                .Where(i => i is not null)
                .Cast<T>()
                .ToList();

            if (manageLifetime)
            {
                foreach (var part in parts.OfType<IDisposable>())
                {
                    _disposableParts.Add(part);
                }
            }

            return parts;
        }

        /// <summary>
        /// Runs the startup tasks.
        /// </summary>
        /// <returns><see cref="Task" />.</returns>
        public Task RunStartupTasksAsync()
        {
            Logger.LogInformation("Running startup tasks");

            EnsureStartupWizardIntegrity();

            Resolve<ITaskManager>().AddTasks(GetExports<IScheduledTask>(false));

            ConfigurationManager.ConfigurationUpdated += OnConfigurationUpdated;
            ConfigurationManager.NamedConfigurationUpdated += OnConfigurationUpdated;

            var ffmpegValid = Resolve<IMediaEncoder>().SetFFmpegPath();

            if (!ffmpegValid)
            {
                throw new FfmpegException("Failed to find valid ffmpeg");
            }

            Logger.LogInformation("ServerId: {ServerId}", SystemId);
            Logger.LogInformation("Core startup complete");
            CoreStartupHasCompleted = true;

            return Task.CompletedTask;
        }

        private void EnsureStartupWizardIntegrity()
        {
            if (ConfigurationManager.CommonConfiguration.IsStartupWizardCompleted)
            {
                return;
            }

            var hasConfiguredAdministrator = Resolve<IUserManager>().GetUsers()
                .Any(user => user.HasPermission(PermissionKind.IsAdministrator) && !string.IsNullOrEmpty(user.Password));

            if (hasConfiguredAdministrator)
            {
                Logger.LogWarning("The startup wizard is marked incomplete but a configured administrator already exists. Marking setup as completed to prevent the unauthenticated setup endpoints from being reachable.");
                ConfigurationManager.Configuration.IsStartupWizardCompleted = true;
                ConfigurationManager.SaveConfiguration();
            }
        }

        /// <inheritdoc/>
        public void Init(IServiceCollection serviceCollection)
        {
            DiscoverTypes();

            ConfigurationManager.AddParts(GetExports<IConfigurationFactory>());

            NetManager = new NetworkManager(ConfigurationManager, _startupConfig, LoggerFactory.CreateLogger<NetworkManager>());

            // Initialize runtime stat collection
            if (ConfigurationManager.Configuration.EnableMetrics)
            {
                _disposableParts.Add(DotNetRuntimeStatsBuilder.Default().StartCollecting());
            }

            var networkConfiguration = ConfigurationManager.GetNetworkConfiguration();
            HttpPort = networkConfiguration.InternalHttpPort;
            HttpsPort = networkConfiguration.InternalHttpsPort;

            // Safeguard against invalid configuration
            if (HttpPort == HttpsPort)
            {
                HttpPort = NetworkConfiguration.DefaultHttpPort;
                HttpsPort = NetworkConfiguration.DefaultHttpsPort;
            }

            CertificatePath = networkConfiguration.CertificatePath;
            Certificate = GetCertificate(CertificatePath, networkConfiguration.CertificatePassword);

            RegisterServices(serviceCollection);

            _pluginManager.RegisterServices(serviceCollection);
        }

        /// <summary>
        /// Registers services/resources with the service collection that will be available via DI.
        /// </summary>
        /// <param name="serviceCollection">Instance of the <see cref="IServiceCollection"/> interface.</param>
        protected virtual void RegisterServices(IServiceCollection serviceCollection)
        {
            serviceCollection.AddSingleton(_startupOptions);

            serviceCollection.AddMemoryCache();

            serviceCollection.AddSingleton<IServerConfigurationManager>(ConfigurationManager);
            serviceCollection.AddSingleton<IConfigurationManager>(ConfigurationManager);
            serviceCollection.AddSingleton<IApplicationHost>(this);
            serviceCollection.AddSingleton<IPluginManager>(_pluginManager);
            serviceCollection.AddSingleton<IApplicationPaths>(ApplicationPaths);
            serviceCollection.AddSingleton<IBackupService, BackupService>();

            serviceCollection.AddSingleton<IFileSystem, ManagedFileSystem>();
            serviceCollection.AddSingleton<IShortcutHandler, MbLinkShortcutHandler>();

            serviceCollection.AddScoped<ISystemManager, SystemManager>();

            serviceCollection.AddSingleton<TmdbClientManager>();
            serviceCollection.AddSingleton<TmdbMovieSimilarProvider>();
            serviceCollection.AddSingleton<TmdbSeriesSimilarProvider>();

            serviceCollection.AddSingleton<ListenBrainzLabsClient>();
            serviceCollection.AddSingleton<ListenBrainzSimilarArtistProvider>();

            // register the generic local metadata provider for comic files
            serviceCollection.AddSingleton<ComicProvider>();

            // register the actual implementations of the local metadata provider for comic files
            serviceCollection.AddSingleton<IComicProvider, ComicBookInfoProvider>();
            serviceCollection.AddSingleton<IComicProvider, ExternalComicInfoProvider>();
            serviceCollection.AddSingleton<IComicProvider, InternalComicInfoProvider>();

            serviceCollection.AddSingleton(NetManager);

            serviceCollection.AddSingleton<ITaskManager, TaskManager>();

            serviceCollection.AddSingleton(_xmlSerializer);

            serviceCollection.AddSingleton<ICryptoProvider, CryptographyProvider>();

            serviceCollection.AddSingleton<ISocketFactory, SocketFactory>();

            serviceCollection.AddSingleton<IInstallationManager, InstallationManager>();

            serviceCollection.AddSingleton<IServerApplicationHost>(this);
            serviceCollection.AddSingleton(ApplicationPaths);

            serviceCollection.AddSingleton<ILocalizationManager, LocalizationManager>();

            serviceCollection.AddSingleton<IBlurayExaminer, BdInfoExaminer>();

            serviceCollection.AddSingleton<IUserDataManager, UserDataManager>();

            serviceCollection.AddSingleton<BaseItemRepository>();
            serviceCollection.AddSingleton<IItemRepository>(sp => sp.GetRequiredService<BaseItemRepository>());
            serviceCollection.AddSingleton<IItemQueryHelpers>(sp => sp.GetRequiredService<BaseItemRepository>());
            serviceCollection.AddSingleton<IItemPersistenceService, ItemPersistenceService>();
            serviceCollection.AddSingleton<INextUpService, NextUpService>();
            serviceCollection.AddSingleton<IItemCountService, ItemCountService>();
            serviceCollection.AddSingleton<ILinkedChildrenService, LinkedChildrenService>();
            serviceCollection.AddSingleton<IPeopleRepository, PeopleRepository>();
            serviceCollection.AddSingleton<IChapterRepository, ChapterRepository>();
            serviceCollection.AddSingleton<IMediaAttachmentRepository, MediaAttachmentRepository>();
            serviceCollection.AddSingleton<IMediaStreamRepository, MediaStreamRepository>();
            serviceCollection.AddSingleton<IKeyframeRepository, KeyframeRepository>();
            serviceCollection.AddSingleton<IItemTypeLookup, ItemTypeLookup>();

            serviceCollection.AddSingleton<IMediaEncoder, Khylo.MediaEncoding.Encoder.MediaEncoder>();
            serviceCollection.AddSingleton<EncodingHelper>();
            serviceCollection.AddSingleton<IPathManager, PathManager>();
            serviceCollection.AddSingleton<IExternalDataManager, ExternalDataManager>();

            // TODO: Refactor to eliminate the circular dependencies here so that Lazy<T> isn't required
            serviceCollection.AddTransient(provider => new Lazy<ILibraryMonitor>(provider.GetRequiredService<ILibraryMonitor>));
            serviceCollection.AddTransient(provider => new Lazy<IProviderManager>(provider.GetRequiredService<IProviderManager>));
            serviceCollection.AddTransient(provider => new Lazy<IUserViewManager>(provider.GetRequiredService<IUserViewManager>));
            serviceCollection.AddTransient(provider => new Lazy<IExternalDataManager>(provider.GetRequiredService<IExternalDataManager>));
            serviceCollection.AddSingleton<ILibraryManager, LibraryManager>();
            serviceCollection.AddSingleton<NamingOptions>();
            serviceCollection.AddSingleton<VideoListResolver>();

            serviceCollection.AddSingleton<IMusicManager, MusicManager>();

            serviceCollection.AddSingleton<ILibraryMonitor, LibraryMonitor>();
            serviceCollection.AddSingleton<DotIgnoreIgnoreRule>();

            serviceCollection.AddSingleton<ISimilarItemsManager, SimilarItemsManager>();

            serviceCollection.AddSingleton<ISearchManager, SearchManager>();
            serviceCollection.AddSingleton<ISearchProvider, SqlSearchProvider>();

            serviceCollection.AddSingleton<IWebSocketManager, WebSocketManager>();

            serviceCollection.AddSingleton<IImageProcessor, ImageProcessor>();

            serviceCollection.AddSingleton<ITVSeriesManager, TVSeriesManager>();

            serviceCollection.AddSingleton<IMediaSourceManager, MediaSourceManager>();

            serviceCollection.AddSingleton<ISubtitleManager, SubtitleManager>();
            serviceCollection.AddSingleton<ILyricManager, LyricManager>();

            serviceCollection.AddSingleton<IProviderManager, ProviderManager>();

            // TODO: Refactor to eliminate the circular dependency here so that Lazy<T> isn't required
            serviceCollection.AddTransient(provider => new Lazy<ILiveTvManager>(provider.GetRequiredService<ILiveTvManager>));
            serviceCollection.AddSingleton<IDtoService, DtoService>();

            serviceCollection.AddSingleton<ISessionManager, SessionManager>();

            serviceCollection.AddSingleton<ICollectionManager, CollectionManager>();
            serviceCollection.AddSingleton<ILimitedConcurrencyLibraryScheduler, LimitedConcurrencyLibraryScheduler>();

            serviceCollection.AddSingleton<IPlaylistManager, PlaylistManager>();
            serviceCollection.AddSingleton<IPlaylistPlaybackStateManager, PlaylistPlaybackStateManager>();

            serviceCollection.AddSingleton<ISyncPlayManager, SyncPlayManager>();

            serviceCollection.AddSingleton<IUserViewManager, UserViewManager>();

            serviceCollection.AddSingleton<IChapterManager, ChapterManager>();

            serviceCollection.AddSingleton<IAuthService, AuthService>();
            serviceCollection.AddSingleton<IQuickConnect, QuickConnectManager>();

            serviceCollection.AddSingleton<ISubtitleParser, SubtitleEditParser>();
            serviceCollection.AddSingleton<ISubtitleEncoder, SubtitleEncoder>();
            serviceCollection.AddSingleton<IKeyframeManager, KeyframeManager>();

            serviceCollection.AddSingleton<IAttachmentExtractor, Khylo.MediaEncoding.Attachments.AttachmentExtractor>();

            serviceCollection.AddSingleton<ITranscodeManager, TranscodeManager>();
            serviceCollection.AddScoped<MediaInfoHelper>();
            serviceCollection.AddScoped<AudioHelper>();
            serviceCollection.AddScoped<DynamicHlsHelper>();
            serviceCollection.AddScoped<IClientEventLogger, ClientEventLogger>();
            serviceCollection.AddSingleton<IDirectoryService, DirectoryService>();

            serviceCollection.AddSingleton<IMediaSegmentManager, MediaSegmentManager>();
            serviceCollection.AddSingleton<KhyloSegmentDetector>();
            serviceCollection.AddSingleton<IMediaSegmentProvider, KhyloMediaSegmentProvider>();
            serviceCollection.AddSingleton<IInvitationManager, InvitationManager>();
            serviceCollection.AddSingleton<ILiveChannelViewingRegistry, LiveChannelViewingRegistry>();
            serviceCollection.AddSingleton<ILiveChannelLogoProvider, TmdbNetworkLogoProvider>();
            serviceCollection.AddSingleton<ILiveChannelManager, LiveChannelManager>();
            serviceCollection.AddSingleton<IWebhookManager, WebhookManager>();
        }

        /// <summary>
        /// Create services registered with the service container that need to be initialized at application startup.
        /// </summary>
        /// <param name="startupConfig">The configuration used to initialise the application.</param>
        /// <returns>A task representing the service initialization operation.</returns>
        public async Task InitializeServices(IConfiguration startupConfig)
        {
            var localizationManager = (LocalizationManager)Resolve<ILocalizationManager>();
            await localizationManager.LoadAll().ConfigureAwait(false);

            SetStaticProperties();

            FindParts();
        }

        private X509Certificate2 GetCertificate(string path, string password)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                // Don't use an empty string password
                password = string.IsNullOrWhiteSpace(password) ? null : password;

                var (localCert, chain) = ServerCertificate.Load(path, password);
                if (!localCert.HasPrivateKey)
                {
                    Logger.LogError("No private key included in SSL cert {CertificateLocation}.", path);
                    return null;
                }

                CertificateChain = chain;
                return localCert;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Error loading cert from {CertificateLocation}", path);
                return null;
            }
        }

        /// <summary>
        /// Dirty hacks.
        /// </summary>
        private void SetStaticProperties()
        {
            // For now there's no real way to inject these properly
            BaseItem.ChapterManager = Resolve<IChapterManager>();
            BaseItem.ChannelManager = Resolve<IChannelManager>();
            BaseItem.ConfigurationManager = ConfigurationManager;
            BaseItem.FileSystem = Resolve<IFileSystem>();
            BaseItem.ItemRepository = Resolve<IItemRepository>();
            BaseItem.ItemCountService = Resolve<IItemCountService>();
            BaseItem.LibraryManager = Resolve<ILibraryManager>();
            BaseItem.LocalizationManager = Resolve<ILocalizationManager>();
            BaseItem.Logger = Resolve<ILogger<BaseItem>>();
            BaseItem.MediaSegmentManager = Resolve<IMediaSegmentManager>();
            BaseItem.MediaSourceManager = Resolve<IMediaSourceManager>();
            BaseItem.ProviderManager = Resolve<IProviderManager>();
            BaseItem.UserDataManager = Resolve<IUserDataManager>();
            CollectionFolder.XmlSerializer = _xmlSerializer;
            CollectionFolder.ApplicationHost = this;
            Folder.UserViewManager = Resolve<IUserViewManager>();
            Folder.CollectionManager = Resolve<ICollectionManager>();
            Folder.LimitedConcurrencyLibraryScheduler = Resolve<ILimitedConcurrencyLibraryScheduler>();
            Episode.MediaEncoder = Resolve<IMediaEncoder>();
            UserView.TVSeriesManager = Resolve<ITVSeriesManager>();
            Video.RecordingsManager = Resolve<IRecordingsManager>();
        }

        /// <summary>
        /// Finds plugin components and register them with the appropriate services.
        /// </summary>
        private void FindParts()
        {
            if (!ConfigurationManager.Configuration.IsPortAuthorized)
            {
                ConfigurationManager.Configuration.IsPortAuthorized = true;
                ConfigurationManager.SaveConfiguration();
            }

            _pluginManager.CreatePlugins();

            Resolve<ILibraryManager>().AddParts(
                GetExports<IResolverIgnoreRule>(),
                GetExports<IItemResolver>(),
                GetExports<IIntroProvider>(),
                GetExports<IBaseItemComparer>(),
                GetExports<ILibraryPostScanTask>());

            Resolve<IProviderManager>().AddParts(
                GetExports<IImageProvider>(),
                GetExports<IMetadataService>(),
                GetExports<IMetadataProvider>(),
                GetExports<IMetadataSaver>(),
                GetExports<IExternalId>(),
                GetExports<IExternalUrlProvider>());

            Resolve<IMediaSourceManager>().AddParts(GetExports<IMediaSourceProvider>());

            Resolve<ISimilarItemsManager>().AddParts(GetExports<ISimilarItemsProvider>());
            Resolve<ISearchManager>().AddParts(GetExports<ISearchProvider>());
        }

        /// <summary>
        /// Discovers the types.
        /// </summary>
        protected void DiscoverTypes()
        {
            Logger.LogInformation("Loading assemblies");

            _allConcreteTypes = GetTypes(GetComposablePartAssemblies()).ToArray();
        }

        private IEnumerable<Type> GetTypes(IEnumerable<Assembly> assemblies)
        {
            foreach (var ass in assemblies)
            {
                Type[] exportedTypes;
                try
                {
                    exportedTypes = ass.GetExportedTypes();
                }
                catch (FileNotFoundException ex)
                {
                    Logger.LogError(ex, "Error getting exported types from {Assembly}", ass.FullName);
                    _pluginManager.FailPlugin(ass);
                    continue;
                }
                catch (TypeLoadException ex)
                {
                    Logger.LogError(ex, "Error loading types from {Assembly}.", ass.FullName);
                    _pluginManager.FailPlugin(ass);
                    continue;
                }

                foreach (Type type in exportedTypes)
                {
                    if (type.IsClass && !type.IsAbstract && !type.IsInterface && !type.IsGenericType)
                    {
                        yield return type;
                    }
                }
            }
        }

        /// <summary>
        /// Called when [configuration updated].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs"/> instance containing the event data.</param>
        private void OnConfigurationUpdated(object sender, EventArgs e)
        {
            var requiresRestart = false;
            var networkConfiguration = ConfigurationManager.GetNetworkConfiguration();

            // Don't do anything if these haven't been set yet
            if (HttpPort != 0 && HttpsPort != 0)
            {
                // Need to restart if ports have changed
                if (networkConfiguration.InternalHttpPort != HttpPort
                    || networkConfiguration.InternalHttpsPort != HttpsPort)
                {
                    if (ConfigurationManager.Configuration.IsPortAuthorized)
                    {
                        ConfigurationManager.Configuration.IsPortAuthorized = false;
                        ConfigurationManager.SaveConfiguration();

                        requiresRestart = true;
                    }
                }
            }

            if (ValidateSslCertificate(networkConfiguration))
            {
                requiresRestart = true;
            }

            if (requiresRestart)
            {
                Logger.LogInformation("App needs to be restarted due to configuration change.");

                NotifyPendingRestart();
            }
        }

        /// <summary>
        /// Validates the SSL certificate.
        /// </summary>
        /// <param name="networkConfig">The new configuration.</param>
        /// <exception cref="FileNotFoundException">The certificate path doesn't exist.</exception>
        private bool ValidateSslCertificate(NetworkConfiguration networkConfig)
        {
            var newPath = networkConfig.CertificatePath;

            if (!string.IsNullOrWhiteSpace(newPath)
                && !string.Equals(CertificatePath, newPath, StringComparison.Ordinal))
            {
                if (File.Exists(newPath))
                {
                    return true;
                }

                throw new FileNotFoundException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Certificate file '{0}' does not exist.",
                        newPath));
            }

            return false;
        }

        /// <summary>
        /// Notifies the kernel that a change has been made that requires a restart.
        /// </summary>
        public void NotifyPendingRestart()
        {
            Logger.LogInformation("App needs to be restarted.");

            var changed = !HasPendingRestart;

            HasPendingRestart = true;

            if (changed)
            {
                EventHelper.QueueEventIfNotNull(HasPendingRestartChanged, this, EventArgs.Empty, Logger);
            }
        }

        /// <summary>
        /// Gets the composable part assemblies.
        /// </summary>
        /// <returns>IEnumerable{Assembly}.</returns>
        protected IEnumerable<Assembly> GetComposablePartAssemblies()
        {
            foreach (var p in _pluginManager.LoadAssemblies())
            {
                yield return p;
            }

            // Include composable parts in the Model assembly
            yield return typeof(SystemInfo).Assembly;

            // Include composable parts in the Common assembly
            yield return typeof(IApplicationHost).Assembly;

            // Include composable parts in the Controller assembly
            yield return typeof(IServerApplicationHost).Assembly;

            // Include composable parts in the Providers assembly
            yield return typeof(ProviderManager).Assembly;

            // Include composable parts in the Photos assembly
            yield return typeof(PhotoProvider).Assembly;

            // Core implementations
            yield return typeof(InstallationManager).Assembly;

            // MediaEncoding
            yield return typeof(Khylo.MediaEncoding.Encoder.MediaEncoder).Assembly;

            // Local metadata
            yield return typeof(BoxSetXmlSaver).Assembly;

            // Xbmc
            yield return typeof(ArtistNfoProvider).Assembly;

            // Network
            yield return typeof(NetworkManager).Assembly;

            // Hls
            yield return typeof(DynamicHlsPlaylistGenerator).Assembly;

            foreach (var i in GetAssembliesWithPartsInternal())
            {
                yield return i;
            }
        }

        protected abstract IEnumerable<Assembly> GetAssembliesWithPartsInternal();

        /// <inheritdoc/>
        public string GetSmartApiUrl(IPAddress remoteAddr)
            => GetSmartApiUrl(remoteAddr, false);

        // Khylo never requires https: a device is given the plain address unless it already came in over https. A device that
        // only trusts official certificates couldn't use the https one when the certificate is self-made.
        private string GetSmartApiUrl(IPAddress remoteAddr, bool isHttps)
        {
            // Published server ends with a /
            if (!string.IsNullOrEmpty(PublishedServerUrl))
            {
                // Published server ends with a '/', so we need to remove it.
                return PublishedServerUrl.Trim('/');
            }

            string smart = NetManager.GetBindAddress(remoteAddr, out var port);
            return GetLocalApiUrl(smart.Trim('/'), GetScheme(isHttps), port);
        }

        /// <inheritdoc/>
        public string GetSmartApiUrl(HttpRequest request)
        {
            // Return the host in the HTTP request as the API URL if not configured otherwise
            if (ConfigurationManager.GetNetworkConfiguration().EnablePublishedServerUriByRequest)
            {
                int? requestPort = request.Host.Port;
                if (requestPort is null
                    || (requestPort == 80 && string.Equals(request.Scheme, "http", StringComparison.OrdinalIgnoreCase))
                    || (requestPort == 443 && string.Equals(request.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
                {
                    requestPort = -1;
                }

                return GetLocalApiUrl(request.Host.Host, request.Scheme, requestPort);
            }

            return GetSmartApiUrl(request.HttpContext.Connection.RemoteIpAddress ?? IPAddress.Loopback, request.IsHttps);
        }

        private string GetScheme(bool isHttps) => isHttps && ListenWithHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;

        /// <inheritdoc/>
        public string GetHomeNetworkUrl(HttpRequest request)
        {
            // An address set on purpose wins
            if (!string.IsNullOrEmpty(PublishedServerUrl))
            {
                return PublishedServerUrl.Trim('/');
            }

            // Already reached through a name or address that other devices can use too
            var host = request.Host.Host;
            if (!string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                && !(IPAddress.TryParse(host, out var requested) && IPAddress.IsLoopback(requested)))
            {
                return GetSmartApiUrl(request);
            }

            // Reached on this computer itself: use the address its home network knows it by
            var address = NetManager.GetAllBindInterfaces(true)
                .Where(i => i.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(i.Address)
                    && !IsVirtualAdapter(i.Name))
                .Select(i => i.Address)
                .Where(a => HomeNetworkRank(a) < 3)
                .OrderBy(HomeNetworkRank)
                .FirstOrDefault();

            return address is null ? null : GetLocalApiUrl(address.ToString(), GetScheme(request.IsHttps));
        }

        // Adapters made by virtual machines and containers: devices at home can't reach the server through them
        private static bool IsVirtualAdapter(string name)
        {
            return !string.IsNullOrEmpty(name)
                && new[] { "vEthernet", "docker", "veth", "br-", "virbr", "vmnet", "VMware", "VirtualBox", "WSL", "Hyper-V", "Loopback" }
                    .Any(prefix => name.Contains(prefix, StringComparison.OrdinalIgnoreCase));
        }

        // Home routers hand out 192.168.x.x most often, then 10.x.x.x; 172.16-31.x.x is mostly containers. 3 = not a home address.
        private static int HomeNetworkRank(IPAddress address)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 192 && bytes[1] == 168)
            {
                return 0;
            }

            if (bytes[0] == 10)
            {
                return 1;
            }

            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            {
                return 2;
            }

            return 3;
        }

        /// <inheritdoc/>
        public string GetSmartApiUrl(string hostname)
        {
            // Published server ends with a /
            if (!string.IsNullOrEmpty(PublishedServerUrl))
            {
                // Published server ends with a '/', so we need to remove it.
                return PublishedServerUrl.Trim('/');
            }

            string smart = NetManager.GetBindAddress(hostname, out var port);
            return GetLocalApiUrl(smart.Trim('/'), null, port);
        }

        /// <inheritdoc/>
        public string GetApiUrlForLocalAccess(IPAddress ipAddress = null, bool allowHttps = true)
        {
            // With an empty source, the port will be null
            var smart = NetManager.GetBindAddress(ipAddress, out _, false);
            var scheme = !allowHttps ? Uri.UriSchemeHttp : null;
            int? port = !allowHttps ? HttpPort : null;
            return GetLocalApiUrl(smart, scheme, port);
        }

        /// <inheritdoc/>
        public string GetLocalApiUrl(string hostname, string scheme = null, int? port = null)
        {
            // If the smartAPI isn't already a complete URL then treat it as a host or ip.
            if (hostname.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || hostname.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return hostname.TrimEnd('/');
            }

            // NOTE: If no BaseUrl is set then UriBuilder appends a trailing slash, but if there is no BaseUrl it does
            // not. For consistency, always trim the trailing slash.
            scheme ??= ListenWithHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
            var isHttps = string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            return new UriBuilder
            {
                Scheme = scheme,
                Host = hostname,
                Port = port ?? (isHttps ? HttpsPort : HttpPort),
                Path = ConfigurationManager.GetNetworkConfiguration().BaseUrl
            }.ToString().TrimEnd('/');
        }

        public IEnumerable<Assembly> GetApiPluginAssemblies()
        {
            var assemblies = _allConcreteTypes
                .Where(i => typeof(ControllerBase).IsAssignableFrom(i))
                .Select(i => i.Assembly)
                .Distinct();

            foreach (var assembly in assemblies)
            {
                Logger.LogDebug("Found API endpoints in plugin {Name}", assembly.FullName);
                yield return assembly;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="dispose"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool dispose)
        {
            if (_disposed)
            {
                return;
            }

            if (dispose)
            {
                var type = GetType();

                Logger.LogInformation("Disposing {Type}", type.Name);

                foreach (var part in _disposableParts.ToArray())
                {
                    var partType = part.GetType();
                    if (partType == type)
                    {
                        continue;
                    }

                    Logger.LogInformation("Disposing {Type}", partType.Name);

                    try
                    {
                        part.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Error disposing {Type}", partType.Name);
                    }
                }

                _disposableParts.Clear();

                _pluginManager?.Dispose();
            }

            _disposed = true;
        }
    }
}
