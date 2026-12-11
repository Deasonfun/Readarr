using System.Linq;
using System.Reflection;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MetadataSource.Hardcover;
using NzbDrone.Core.Validation;
using NzbDrone.Http.REST.Attributes;
using Readarr.Http;
using Readarr.Http.REST;

namespace Prowlarr.Api.V1.Config
{
    [V1ApiController("config/development")]
    public class DevelopmentConfigController : RestController<DevelopmentConfigResource>
    {
        private readonly IConfigFileProvider _configFileProvider;
        private readonly IConfigService _configService;
        private readonly IHardcoverConnectionTester _hardcoverConnectionTester;

        public DevelopmentConfigController(IConfigFileProvider configFileProvider,
                                IConfigService configService,
                                IHardcoverConnectionTester hardcoverConnectionTester)
        {
            _configFileProvider = configFileProvider;
            _configService = configService;
            _hardcoverConnectionTester = hardcoverConnectionTester;

            SharedValidator.RuleFor(c => c.MetadataSource).IsValidUrl().When(c => !c.MetadataSource.IsNullOrWhiteSpace());
        }

        protected override DevelopmentConfigResource GetResourceById(int id)
        {
            return GetDevelopmentConfig();
        }

        [HttpGet]
        public DevelopmentConfigResource GetDevelopmentConfig()
        {
            var resource = DevelopmentConfigResourceMapper.ToResource(_configFileProvider, _configService);
            resource.Id = 1;

            return resource;
        }

        /// <summary>
        /// Runs one cheap GraphQL query through the normal client path, so the shared rate
        /// limiter applies. Reports OK vs HTTP status, with a distinct message for rate limits.
        /// The token is never included in the response.
        /// </summary>
        [HttpPost("test")]
        [Produces("application/json")]
        public HardcoverConnectionTestResult TestHardcoverConnection()
        {
            return _hardcoverConnectionTester.Test();
        }

        [RestPutById]
        public ActionResult<DevelopmentConfigResource> SaveDevelopmentConfig(DevelopmentConfigResource resource)
        {
            // The UI never receives the secret: it holds the mask and posts it back on every
            // save. A mask or an omitted field therefore means "keep the stored token", while an
            // empty string is an explicit clear.
            resource.HardcoverApiToken = HardcoverTokenResolver.NormalizeSubmittedToken(resource.HardcoverApiToken, _configService.HardcoverApiToken);

            var dictionary = resource.GetType()
                                     .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                                     .Where(prop => prop.Name != nameof(DevelopmentConfigResource.HardcoverApiKeyFromEnv))
                                     .ToDictionary(prop => prop.Name, prop => prop.GetValue(resource, null));

            _configFileProvider.SaveConfigDictionary(dictionary);
            _configService.SaveConfigDictionary(dictionary);

            return Accepted(resource.Id);
        }
    }
}
