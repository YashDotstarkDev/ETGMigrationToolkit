using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common.Services;
using Migration.Tool.Extensions.CommunityMigrations;
using Migration.Tool.Extensions.CustomMigrations;
using Migration.Tool.Extensions.DefaultMigrations;
using Migration.Tool.Extensions.MetaData;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source;
using Migration.Tool.Source.Mappers.ContentItemMapperDirectives;
using static Migration.Tool.Extensions.CustomMigrations.GenericChildLinkDirector;

namespace Migration.Tool.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection UseCustomizations(this IServiceCollection services)
    {
        services.AddTransient<IFieldMigration, AssetMigration>();
        services.AddTransient<IFieldMigration, SampleTextMigration>();

        services.AddTransient<IWidgetPropertyMigration, WidgetFileMigration>();
        services.AddTransient<IWidgetPropertyMigration, WidgetPathSelectorMigration>();
        services.AddTransient<IWidgetPropertyMigration, WidgetPageSelectorMigration>();

        //services.AddWidgetPageSelectorToCombinedSelector(
        //    ("DancingGoat.HomePage.CafeCardWidget", "SelectedCafes"),
        //    ("DancingGoat.LandingPage.ProductCardWidget", "SelectedProducts")
        //);

        services.AddMetaDataSchemaMigration();

        services.AddWidgetPathSelectorToCombinedSelector(
            ("ETG.Web.Widget.FeaturedTiles", "Path"),
            ("ETG.Web.Widget.ImageGallery", "ImagePaths"),
            ("ETG.Web.Widget.ImageSlider", "ImagePaths"),
            ("ETG.Web.Widget.SmallTiles", "Path")
        );

        services.AddSinglePathSelectorToCombinedSelector(
            ("ETG.Container", "ContainerProofPointsFolder"),
            ("ETG.CTAIcon", "CTAIconUrl"),
            ("ETG.CTAImage", "CTAImageUrl"),
            ("ETG.Homepage", "HomepageFeaturedTilesFolder"),
            ("ETG.Homepage", "HomepageHeroSlideShowFolder"),
            ("ETG.Homepage", "HomepageProofPointsFolder"),
            ("ETG.Link", "LinkCommonUrl"),
            ("ETG.Link", "LinkPath"),
            ("ETG.Tour", "TourAlternativeDatesPath"),
            ("ETG.Tour", "TourFAQFolder"),
            ("ETG.Tour", "TourInPartnershipPath")
        );

        services.AddK13MultipleChoiceMigration(
            ("ETG.Cruise", "TourPriceInclusions"),
            ("ETG.OptionalExtras", "OptionalExtrasDaysOfWeek"),
            ("ETG.Tour", "TourDepartureDaysOfWeek"),
            ("ETG.Tour", "TourPriceInclusions"),
            ("ETG.TourItinerary", "TourItineraryInclusion"),
            ("ETG.TourPricing", "TourPricingDepartureCities1"),
            ("ETG.TourPricing", "TourPricingDepartureCities2"),
            ("ETG.TourPricing", "TourPricingDepartureCities3"),
            ("ETG.TourPricing", "TourPricingDepartureCities4")
        );

        services.AddUrlSelectorToCombinedSelector(
            internalDomains:
            [
                "www.entiretravel.com.au",
                "entiretravel.com.au",
                "https://www.entiretravel.com.au"
            ],
            fields:
            [
                ("ETG.Container", "ContainerHeroContactUsCtaPath"),
                ("ETG.Container", "ContainerRedirect"),
                ("ETG.ImageTileCta", "CtaUrl"),
            ]);

        services.AddReusableContentChildLinkDirector(
            ("ETG.AccordionItemFolder", "SelectedAccordionItems", "ETG.AccordionItem"),
            ("ETG.BrochureFolder", "SelectedBrochures", "ETG.Brochure"),
            ("ETG.DiscountAndOfferFolder", "SelectedDiscountAndOffers", "ETG.DiscountAndOffer"),
            ("ETG.DiscountAndOfferFolder", "SelectedDiscountAndOfferFolders", "ETG.DiscountAndOfferFolder"),
            ("etg.documentlinkfolder", "SelectedDocumentLinks", "etg.DocumentLink"),
            ("ETG.GenericTourTileFolder", "SelectedGenericTourTiles", "ETG.GenericTourTile"),
            ("ETG.HotelFolder", "SelectedHotels", "ETG.Hotel"),
            ("ETG.HotelFolder", "SelectedHotelFolders", "ETG.HotelFolder"),
            ("ETG.ImageFolder", "SelectedImages", "ETG.Image"),
            ("ETG.ImageTileCtaFolder", "SelectedImageTileCtas", "ETG.ImageTileCta"),
            ("ETG.InclusionFolder", "SelectedTourInclusions", "ETG.TourInclusion"),
            ("ETG.ItineraryFolder", "SelectedTourItineraries", "ETG.TourItinerary"),
            ("ETG.OptionalExtrasFolder", "SelectedOptionalExtrases", "ETG.OptionalExtras"),
            //("ETG.QuickLinksFolder", "SelectedQuickLinkItems", "ETG.QuickLinkItem"),
            ("ETG.RoomUpgradeFolder", "SelectedRoomUpgrades", "ETG.RoomUpgrade"),
            ("ETG.ToolkitFolder", "SelectedToolkits", "ETG.Toolkit"),
            ("ETG.TourHighlightFolder", "SelectedTourBonuses", "ETG.TourBonus"),
            ("ETG.TourHighlightFolder", "SelectedTourHighlilghts", "ETG.TourHighlilght"),
            ("ETG.TourItinerary", "SelectedFreedomOfChoiceOptions", "ETG.FreedomOfChoiceOption"),
            ("ETG.TourPricingFolder", "SelectedTourPricings", "ETG.TourPricing"),
            ("ETG.TourUpgradesFolder", "SelectedTourUpdateLinkedDocuments", "ETG.TourUpdateLinkedDocument"),
            ("ETG.WebinarFolder", "SelectedWebinars", "ETG.Webinar")
        );

        services.AddWebsitePageChildLinkDirector(
            ("ETG.AgentPortalMainPage", "Selecteddocumentlinkfolders", "etg.documentlinkfolder"),
            ("ETG.AgentPortalMainPage", "SelectedToolkitFolders", "ETG.ToolkitFolder"),
            ("ETG.AgentPortalMainPage", "SelectedWebinarFolders", "ETG.WebinarFolder"),
            ("ETG.Article", "SelectedImageTileCtaFolders", "ETG.ImageTileCtaFolder"),
            ("ETG.Container", "SelectedImageFolders", "ETG.ImageFolder"),
            ("ETG.Container", "SelectedImageTileCtaFolders", "ETG.ImageTileCtaFolder"),
            ("ETG.Destination", "SelectedAccordionItemFolders", "ETG.AccordionItemFolder"),
            ("ETG.Destination", "SelectedImageFolders", "ETG.ImageFolder"),
            ("ETG.Destination", "SelectedImageTileCtaFolders", "ETG.ImageTileCtaFolder"),
            //("ETG.Destination", "SelectedQuickLinksFolders", "ETG.QuickLinksFolder"),
            ("ETG.Experience", "SelectedImageFolders", "ETG.ImageFolder"),
            ("ETG.Experience", "SelectedImageTileCtaFolders", "ETG.ImageTileCtaFolder"),
            ("ETG.Folder", "SelectedContacts", "ETG.Contact"),
            ("ETG.Folder", "SelectedCTAIcons", "ETG.CTAIcon"),
            ("ETG.Folder", "SelectedCTAImages", "ETG.CTAImage"),
            ("ETG.Folder", "SelectedEnquiryContacts", "ETG.EnquiryContact"),
            ("ETG.Folder", "SelectedFAQs", "ETG.FAQ"),
            ("ETG.Folder", "SelectedFeatureTiles", "ETG.FeatureTile"),
            ("ETG.Folder", "SelectedImages", "ETG.Image"),
            ("ETG.Folder", "SelectedSiteSelectorPopups", "ETG.SiteSelectorPopup"),
            ("ETG.Folder", "SelectedThemedPackages", "ETG.ThemedPackage"),
            ("ETG.Homepage", "SelectedImageFolders", "ETG.ImageFolder"),
            ("ETG.Homepage", "SelectedImageTileCtaFolders", "ETG.ImageTileCtaFolder"),
            ("ETG.PaymentPage", "SelectedPaymentOptions", "ETG.PaymentOption"),
            ("ETG.Tour", "Selecteddocumentlinkfolders", "etg.documentlinkfolder"),
            ("ETG.Tour", "SelectedGenericTourTileFolders", "ETG.GenericTourTileFolder"),
            ("ETG.Tour", "SelectedImageFolders", "ETG.ImageFolder"),
            ("ETG.Tour", "SelectedInclusionFolders", "ETG.InclusionFolder"),
            ("ETG.Tour", "SelectedItineraryFolders", "ETG.ItineraryFolder"),
            ("ETG.Tour", "SelectedOptionalExtrasFolders", "ETG.OptionalExtrasFolder"),
            ("ETG.Tour", "SelectedRoomUpgradeFolders", "ETG.RoomUpgradeFolder"),
            ("ETG.Tour", "SelectedTourHighlightFolders", "ETG.TourHighlightFolder"),
            ("ETG.Tour", "SelectedTourPricingFolders", "ETG.TourPricingFolder"),
            ("ETG.Tour", "SelectedTourUpgradesFolders", "ETG.TourUpgradesFolder"),
            ("ETG.TravelTypeDetail", "SelectedImageFolders", "ETG.ImageFolder"),
            ("ETG.TravelTypeLanding", "SelectedImageFolders", "ETG.ImageFolder")
        );

        //services.AddCustomModuleCodeNameSelectorMigration(
        //    ("ETG.Article", "ArticleAuthor", "etg.articleauthor", "ArticleAuthorGuid"),
        //    ("ETG.Article", "ArticleCategories", "etg.articlecategory", "ArticleCategoryGuid"),
        //    ("ETG.Cruise", "TourTypes", "etg.tourtype", "TourTypeCodeName"),
        //    ("ETG.Tour", "TourTypes", "etg.tourtype", "TourTypeCodeName"),
        //    ("BizForm.Enquire", "AssignedUserGuid", "cms.user", "UserGuid")
        //);

        services.AddUniSelectorMigration(
            //("BizForm.Enquire", "AssignedUserGuid", "cms.user", "UserGuid", UniSelectorTarget.ObjectGlobalIdentifiers),
            ("ETG.Article", "ArticleDestinations", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Article", "ArticleExperiences", "cms.document.etg.experience", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Article", "ArticleTravelTypes", "cms.document.etg.traveltypedetail", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Article", "ArticleAuthor", "etg.articleauthor", "ArticleAuthorGuid", UniSelectorTarget.ObjectGlobalIdentifiers),
            ("ETG.Article", "ArticleCategories", "etg.articlecategory", "ArticleCategoryGuid", UniSelectorTarget.ObjectGlobalIdentifiers),
            ("ETG.Brochure", "Destinations", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Cruise", "TourDiscountAndOffer", "cms.document.etg.discountandoffer", "NodeGuid", UniSelectorTarget.PagesAndReusableContent),
            ("ETG.Cruise", "TourExperiences", "cms.document.etg.experience", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Cruise", "TourHotels", "cms.document.etg.hotel", "NodeGuid", UniSelectorTarget.PagesAndReusableContent),
            ("ETG.Cruise", "TourPrimaryCountry", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Cruise", "TourSubCountries", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Cruise", "TourTypes", "etg.tourtype", "TourTypeCodeName", UniSelectorTarget.ObjectGlobalIdentifiers),
            ("ETG.Destination", "DestinationFeatureCruises", "cms.document.etg.cruise", "TourCode", UniSelectorTarget.Pages),
            ("ETG.Destination", "DestinationFeatureTours", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.DestinationExpertTeam", "DestinationExpertTeamDestinations", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.DestinationExpertTeam", "DestinationExpertTeamFavouriteTourCode", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.DestinationExpertTeam", "DestinationExpertTeamFeatureCruises", "cms.document.etg.cruise", "TourCode", UniSelectorTarget.Pages),
            ("ETG.DestinationExpertTeam", "DestinationExpertTeamFeatureTours", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.Experience", "ExperienceFeatureCruises", "cms.document.etg.cruise", "TourCode", UniSelectorTarget.Pages),
            ("ETG.Experience", "ExperienceFeatureTours", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.Homepage", "HomepageDestinationExpertGuid", "cms.document.etg.destinationexpertteam", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Homepage", "HomepageExperiences", "cms.document.etg.experience", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Homepage", "HomepageFeatureTours", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.Homepage", "HomepageFeatureTours2", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.RoomUpgrade", "RoomUpgradeHotelGuid", "cms.document.etg.hotel", "NodeGuid", UniSelectorTarget.PagesAndReusableContent),
            ("ETG.Tour", "TourDiscountAndOffer", "cms.document.etg.discountandoffer", "NodeGuid", UniSelectorTarget.PagesAndReusableContent),
            ("ETG.Tour", "TourExperiences", "cms.document.etg.experience", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Tour", "TourHotels", "cms.document.etg.hotel", "NodeGuid", UniSelectorTarget.PagesAndReusableContent),
            ("ETG.Tour", "TourPrimaryCountry", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Tour", "TourPrimaryExperience", "cms.document.etg.experience", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Tour", "TourRelatedTourCodes", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages),
            ("ETG.Tour", "TourSubCountries", "cms.document.etg.destination", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.Tour", "TourTypes", "etg.tourtype", "TourTypeCodeName", UniSelectorTarget.ObjectCodeNames),
            ("ETG.TourPricing", "TourPricingTourGuid", "cms.document.etg.tour", "NodeGuid", UniSelectorTarget.Pages),
            ("ETG.TourUpdateLinkedDocument", "TourUpgradesTourCode", "cms.document.etg.tour", "TourCode", UniSelectorTarget.Pages)
        );

        services.AddIntegerDropDownToTextDropDownMigration(
            ("ETG.Cruise", "TourCruiseType"),
            ("ETG.Tour", "TourCruiseType"),
            ("ETG.Tour", "TourIsUpgrade")
        );

        services.AddIntegerRadioButtonToTextRadioButtonMigration(
            ("ETG.Tour", "TourDepartureDatesOption")
        );

        services.AddUniqueIdentifierToCombinedSelectorMigration(
            ("etg.DocumentLink", "LinkDocumentGuid")
        );

        services.AddFloatingPointDataTypeToTextDataTypeMigration(
            ("ETG.Destination", "DestinationLatitude"),
            ("ETG.Destination", "DestinationLongitude"),
            ("ETG.Hotel", "HotelReview"),
            ("ETG.Tour", "TourDepositRequiredPercentage"),
            ("ETG.Tour", "TourSaleComissionPercent"),
            ("ETG.TourItinerary", "TourItineraryLatitude"),
            ("ETG.TourItinerary", "TourItineraryLongitude")
        );

        return services;
    }

    public static IServiceCollection AddWidgetPageSelectorToCombinedSelector(
        this IServiceCollection services,
        params (string WidgetTypeIdentifier, string PropertyName)[] mappings)
    {
        services.AddTransient<IWidgetPropertyMigration, WidgetPageSelectorToCombinedSelectorMigration>();

        foreach (var group in mappings.GroupBy(m => m.WidgetTypeIdentifier, StringComparer.InvariantCultureIgnoreCase))
        {
            var widgetTypeIdentifier = group.Key;
            IReadOnlyList<string> propertyNames = group.Select(m => m.PropertyName).ToList().AsReadOnly();

            services.AddTransient<IWidgetMigration>(_ =>
                new WidgetPageSelectorToCombinedSelectorMigration.WidgetRouter(
                    widgetTypeIdentifier,
                    propertyNames
                )
            );
        }

        return services;
    }

    public static IServiceCollection AddIntegerDropDownToTextDropDownMigration(
        this IServiceCollection services,
        params (
            string SourceClassName,
            string SourceFieldName)[] fields)
    {
        if (fields.Length == 0)
        {
            throw new ArgumentException(
                "At least one Integer dropdown field must be provided.",
                nameof(fields));
        }

        foreach ((
            string sourceClassName,
            string sourceFieldName) in fields)
        {
            if (string.IsNullOrWhiteSpace(sourceClassName)
                || string.IsNullOrWhiteSpace(sourceFieldName))
            {
                throw new ArgumentException(
                    "SourceClassName and SourceFieldName are required " +
                    "for every Integer dropdown mapping.",
                    nameof(fields));
            }

            var mapping =
                new IntegerDropDownToTextDropDownMapping(
                    sourceClassName,
                    sourceFieldName);

            services.AddTransient<IFieldMigration>(
                serviceProvider =>
                    new IntegerDropDownToTextDropDownMigration(
                        mapping,
                        serviceProvider.GetRequiredService<
                            ILogger<
                                IntegerDropDownToTextDropDownMigration>>()));
        }

        return services;
    }

    public static IServiceCollection AddIntegerRadioButtonToTextRadioButtonMigration(
        this IServiceCollection services,
        params (
            string SourceClassName,
            string SourceFieldName)[] fields)
    {
        if (fields.Length == 0)
        {
            throw new ArgumentException(
                "At least one Integer radio-button field must be provided.",
                nameof(fields));
        }

        foreach ((
            string sourceClassName,
            string sourceFieldName) in fields)
        {
            if (string.IsNullOrWhiteSpace(sourceClassName)
                || string.IsNullOrWhiteSpace(sourceFieldName))
            {
                throw new ArgumentException(
                    "SourceClassName and SourceFieldName are required " +
                    "for every Integer radio-button mapping.",
                    nameof(fields));
            }

            var mapping =
                new IntegerRadioButtonToTextRadioButtonMapping(
                    sourceClassName,
                    sourceFieldName);

            services.AddTransient<IFieldMigration>(
                serviceProvider =>
                    new IntegerRadioButtonToTextRadioButtonMigration(
                        mapping,
                        serviceProvider.GetRequiredService<
                            ILogger<
                                IntegerRadioButtonToTextRadioButtonMigration>>()));
        }

        return services;
    }

    public static IServiceCollection AddUniSelectorMigration(
           this IServiceCollection services,
           params (
               string SourceClassName,
               string TargetFieldName,
               string ObjectType,
               string ReturnColumnName,
               UniSelectorTarget TargetType)[] mappings)
    {
        if (mappings.Length == 0)
        {
            throw new ArgumentException(
                "At least one Uni selector mapping must be provided.",
                nameof(mappings));
        }

        foreach ((
            string sourceClassName,
            string targetFieldName,
            string objectType,
            string returnColumnName,
            UniSelectorTarget targetType) in mappings)
        {
            var mapping = new UniSelectorMapping(
                sourceClassName,
                targetFieldName,
                objectType,
                returnColumnName,
                targetType);

            if (string.IsNullOrWhiteSpace(mapping.SourceClassName)
                || string.IsNullOrWhiteSpace(mapping.TargetFieldName)
                || string.IsNullOrWhiteSpace(mapping.ObjectType)
                || string.IsNullOrWhiteSpace(mapping.ReturnColumnName))
            {
                throw new ArgumentException(
                    "SourceClassName, TargetFieldName, ObjectType, and " +
                    "ReturnColumnName are required for every Uni selector mapping.",
                    nameof(mappings));
            }

            bool selectsPages = mapping.ObjectType.StartsWith(
                "cms.document.",
                StringComparison.OrdinalIgnoreCase);

            if ((mapping.TargetType is UniSelectorTarget.Pages
                    or UniSelectorTarget.PagesAndReusableContent)
                && !selectsPages)
            {
                throw new ArgumentException(
                    $"Mapping '{mapping.SourceClassName}.{mapping.TargetFieldName}' " +
                    $"targets content, but object type '{mapping.ObjectType}' " +
                    "is not a cms.document.* page object type.",
                    nameof(mappings));
            }

            if (mapping.TargetType == UniSelectorTarget.ObjectGlobalIdentifiers
                && selectsPages)
            {
                throw new ArgumentException(
                    $"Mapping '{mapping.SourceClassName}.{mapping.TargetFieldName}' " +
                    "selects pages. Use Pages or PagesAndReusableContent instead " +
                    "of ObjectGlobalIdentifiers.",
                    nameof(mappings));
            }

            services.AddTransient<IFieldMigration>(serviceProvider =>
                new UniSelectorToSelectorMigration(
                    mapping,
                    serviceProvider.GetRequiredService<ModelFacade>(),
                    serviceProvider.GetRequiredService<ISpoiledGuidContext>(),
                    serviceProvider.GetRequiredService<
                        ILogger<UniSelectorToSelectorMigration>>()));
        }

        return services;
    }

    //public static IServiceCollection AddCustomModuleCodeNameSelectorMigration(
    //    this IServiceCollection services,
    //    params (
    //        string SourceClassName,
    //        string TargetFieldName,
    //        string CustomModuleObjectType,
    //        string ReturnColumnName)[] mappings)
    //{
    //    if (mappings.Length == 0)
    //    {
    //        throw new ArgumentException(
    //            "At least one custom module selector mapping must be provided.",
    //            nameof(mappings));
    //    }

    //    foreach ((
    //        string sourceClassName,
    //        string targetFieldName,
    //        string customModuleObjectType,
    //        string returnColumnName) in mappings)
    //    {
    //        var mapping = new CustomModuleCodeNameMapping(
    //            sourceClassName,
    //            targetFieldName,
    //            customModuleObjectType,
    //            returnColumnName);

    //        if (string.IsNullOrWhiteSpace(mapping.SourceClassName)
    //            || string.IsNullOrWhiteSpace(mapping.TargetFieldName)
    //            || string.IsNullOrWhiteSpace(mapping.CustomModuleObjectType)
    //            || string.IsNullOrWhiteSpace(mapping.ReturnColumnName))
    //        {
    //            throw new ArgumentException(
    //                "SourceClassName, TargetFieldName, CustomModuleObjectType, and " +
    //                "ReturnColumnName are required for every custom module selector mapping.",
    //                nameof(mappings));
    //        }

    //        services.AddTransient<IFieldMigration>(serviceProvider =>
    //            new CustomModuleCodeNameSelectorMigration(
    //                mapping,
    //                serviceProvider.GetRequiredService<ModelFacade>(),
    //                serviceProvider.GetRequiredService<
    //                    ILogger<CustomModuleCodeNameSelectorMigration>>()));
    //    }

    //    return services;
    //}

    public static IServiceCollection AddUniqueIdentifierToCombinedSelectorMigration(
        this IServiceCollection services,
        params (
            string SourceClassName,
            string SourceFieldName)[] fields)
    {
        if (fields.Length == 0)
        {
            throw new ArgumentException(
                "At least one Unique identifier field must be provided.",
                nameof(fields));
        }

        foreach ((
            string sourceClassName,
            string sourceFieldName) in fields)
        {
            if (string.IsNullOrWhiteSpace(sourceClassName)
                || string.IsNullOrWhiteSpace(sourceFieldName))
            {
                throw new ArgumentException(
                    "SourceClassName and SourceFieldName are required " +
                    "for every Unique identifier mapping.",
                    nameof(fields));
            }

            var mapping =
                new UniqueIdentifierToCombinedSelectorMapping(
                    sourceClassName,
                    sourceFieldName);

            services.AddTransient<IFieldMigration>(
                serviceProvider =>
                    new UniqueIdentifierToCombinedSelectorMigration(
                        mapping,
                        serviceProvider.GetRequiredService<
                            ISpoiledGuidContext>(),
                        serviceProvider.GetRequiredService<
                            ILogger<
                                UniqueIdentifierToCombinedSelectorMigration>>()));
        }

        return services;
    }

    public static IServiceCollection AddFloatingPointDataTypeToTextDataTypeMigration(this IServiceCollection services,
            params (
                string SourceClassName,
                string SourceFieldName)[] fields)
    {
        if (fields.Length == 0)
        {
            throw new ArgumentException(
                "At least one Floating-point field must be provided.",
                nameof(fields));
        }

        foreach ((
            string sourceClassName,
            string sourceFieldName) in fields)
        {
            if (string.IsNullOrWhiteSpace(sourceClassName)
                || string.IsNullOrWhiteSpace(sourceFieldName))
            {
                throw new ArgumentException(
                    "SourceClassName and SourceFieldName are required " +
                    "for every Floating-point mapping.",
                    nameof(fields));
            }

            var mapping =
                new FloatingPointToTextMapping(
                    sourceClassName,
                    sourceFieldName);

            services.AddTransient<IFieldMigration>(
                serviceProvider =>
                    new FloatingPointDataTypeToTextDataTypeMigration(
                        mapping,
                        serviceProvider.GetRequiredService<
                            ILogger<
                                FloatingPointDataTypeToTextDataTypeMigration>>()));
        }

        return services;
    }

    public static IServiceCollection AddWidgetPathSelectorToCombinedSelector(
    this IServiceCollection services,
    params (string WidgetTypeIdentifier, string PropertyName)[] mappings)
    {
        services.AddTransient<IWidgetPropertyMigration, WidgetPathSelectorToCombinedSelectorMigration>();

        foreach (var group in mappings.GroupBy(m => m.WidgetTypeIdentifier, StringComparer.InvariantCultureIgnoreCase))
        {
            var widgetTypeIdentifier = group.Key;
            IReadOnlyList<string> propertyNames = group.Select(m => m.PropertyName).ToList().AsReadOnly();

            services.AddTransient<IWidgetMigration>(_ =>
                new WidgetPathSelectorToCombinedSelectorMigration.WidgetRouter(widgetTypeIdentifier, propertyNames));
        }

        return services;
    }

    public static IServiceCollection AddReusableContentChildLinkDirector(
        this IServiceCollection services,
        params (string SourceClassName, string TargetFieldName, string ChildClassName)[] mappings)
        => AddGenericChildLinkDirector(services, mappings);

    public static IServiceCollection AddWebsitePageChildLinkDirector(
        this IServiceCollection services,
        params (string SourceClassName, string TargetFieldName, string ChildClassName)[] mappings)
        => AddGenericChildLinkDirector(services, mappings);

    private static IServiceCollection AddGenericChildLinkDirector(
        IServiceCollection services,
        params (string SourceClassName, string TargetFieldName, string ChildClassName)[] mappings)
    {
        if (mappings.Length == 0)
        {
            throw new ArgumentException("At least one mapping must be provided.", nameof(mappings));
        }

        var childLinkMappings = mappings
            .Select(m => new ChildLinkMapping(m.SourceClassName, m.TargetFieldName, m.ChildClassName))
            .ToList()
            .AsReadOnly();

        services.AddTransient<ContentItemDirectorBase>(sp =>
            new GenericChildLinkDirector(
                childLinkMappings,
                sp.GetRequiredService<ModelFacade>(),
                sp.GetRequiredService<ILogger<GenericChildLinkDirector>>()));

        return services;
    }

    public static IServiceCollection AddSinglePathSelectorToCombinedSelector(
    this IServiceCollection services,
    params (string SourceClassName, string SourceFieldName)[] configuredFields)
    {
        if (configuredFields.Length == 0)
        {
            throw new ArgumentException(
                "At least one page type and field mapping is required.",
                nameof(configuredFields));
        }

        var mappings = configuredFields
            .Select(item => new SinglePathSelectorMapping(
                item.SourceClassName,
                item.SourceFieldName))
            .ToArray();

        services.AddTransient<IFieldMigration>(serviceProvider =>
            new SinglePathSelectorToCombinedSelectorMigration(
                mappings,
                serviceProvider.GetRequiredService<ModelFacade>(),
                serviceProvider.GetRequiredService<ISpoiledGuidContext>(),
                serviceProvider.GetRequiredService<
                    ILogger<SinglePathSelectorToCombinedSelectorMigration>>()));

        return services;
    }

    public static IServiceCollection AddUrlSelectorToCombinedSelector(
       this IServiceCollection services,
       string[] internalDomains,
       params (string SourceClassName, string SourceFieldName)[] fields)
    {
        if (internalDomains.Length == 0)
        {
            throw new ArgumentException(
                "At least one internal domain must be provided.",
                nameof(internalDomains));
        }

        if (fields.Length == 0)
        {
            throw new ArgumentException(
                "At least one page type and field mapping must be provided.",
                nameof(fields));
        }

        IReadOnlySet<string> configuredDomains = internalDomains
            .Where(domain => !string.IsNullOrWhiteSpace(domain))
            .Select(NormalizeInternalDomain)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (configuredDomains.Count == 0)
        {
            throw new ArgumentException(
                "At least one valid internal domain must be provided.",
                nameof(internalDomains));
        }

        UrlSelectorMapping[] mappings = fields
            .Where(field =>
                !string.IsNullOrWhiteSpace(field.SourceClassName) &&
                !string.IsNullOrWhiteSpace(field.SourceFieldName))
            .Select(field => new UrlSelectorMapping(
                field.SourceClassName.Trim(),
                field.SourceFieldName.Trim()))
            .ToArray();

        if (mappings.Length == 0)
        {
            throw new ArgumentException(
                "At least one valid page type and field mapping must be provided.",
                nameof(fields));
        }

        services.AddTransient<IFieldMigration>(serviceProvider =>
            new UrlSelectorToCombinedSelectorMigration(
                mappings,
                configuredDomains,
                serviceProvider.GetRequiredService<ModelFacade>(),
                serviceProvider.GetRequiredService<ISpoiledGuidContext>(),
                serviceProvider.GetRequiredService<
                    ILogger<UrlSelectorToCombinedSelectorMigration>>()));

        return services;
    }

    private static string NormalizeInternalDomain(
        string configuredDomain)
    {
        string value = configuredDomain.Trim();

        if (Uri.TryCreate(
                value,
                UriKind.Absolute,
                out Uri? absoluteUri))
        {
            return absoluteUri.Host;
        }

        value = value.TrimEnd('/');

        int slashPosition = value.IndexOf('/');

        if (slashPosition >= 0)
        {
            value = value[..slashPosition];
        }

        return value;
    }
}
