using System;

namespace XboxGamingBarHelper.Core
{
    /// <summary>
    /// Shared URL validation for privileged helper paths that download and/or
    /// execute remote content. The helper runs elevated, so a loose host check
    /// turns any pipe command into a "download and run anything" primitive.
    ///
    /// Every check here must be an exact host match or a true subdomain match
    /// — never a bare suffix check. The previous <c>host.EndsWith("github.com")</c>
    /// pattern also accepted attacker-owned hosts such as <c>evilgithub.com</c>
    /// and <c>github.com.evil.tld</c>.
    /// </summary>
    internal static class UrlSecurity
    {
        /// <summary>True when the URI is absolute and uses HTTPS.</summary>
        public static bool IsHttps(Uri uri)
        {
            return uri != null
                && uri.IsAbsoluteUri
                && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when <paramref name="host"/> is <paramref name="domain"/> itself
        /// or a subdomain of it, using a dot boundary. Comparison is
        /// case-insensitive and ignores a trailing dot (FQDN form).
        ///
        /// <para>
        /// "github.com"        → true  (exact)
        /// "api.github.com"    → true  (subdomain)
        /// "evilgithub.com"    → false (no dot boundary)
        /// "github.com.evil.tld" → false (domain is not a suffix)
        /// </para>
        /// </summary>
        public static bool IsDomainOrSubdomain(string host, string domain)
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(domain))
            {
                return false;
            }

            host = host.Trim().TrimEnd('.').ToLowerInvariant();
            domain = domain.Trim().TrimStart('.').TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0 || domain.Length == 0)
            {
                return false;
            }

            return string.Equals(host, domain, StringComparison.Ordinal)
                || host.EndsWith("." + domain, StringComparison.Ordinal);
        }

        /// <summary>
        /// True when <paramref name="url"/> is a well-formed absolute HTTPS URL
        /// whose host is one of <paramref name="domains"/> or a subdomain of one.
        /// </summary>
        public static bool IsHttpsUrlOnDomains(string url, params string[] domains)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsHttps(uri))
            {
                return false;
            }
            if (domains == null)
            {
                return false;
            }

            foreach (var domain in domains)
            {
                if (IsDomainOrSubdomain(uri.Host, domain))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
