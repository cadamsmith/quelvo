using System.ServiceModel.Syndication;

namespace Legacy.LookAlikes.Feeds;

// Synthetic fixture: syndication lives under System.ServiceModel but is not WCF hosting.
public static class AtomFeed
{
    public static SyndicationFeed Create() => new SyndicationFeed("Releases", "Latest releases", null);
}
