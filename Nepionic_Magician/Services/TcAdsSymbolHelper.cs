using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Nepionic_Magician.Api;
using TwinCAT;
using TwinCAT.Ads;
using TwinCAT.Ads.TypeSystem;
using TwinCAT.TypeSystem;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Wraps the modern symbolic (dynamic) ADS symbol-access API - IValueSymbol.ReadValue/WriteValue
    /// via a DynamicTree SymbolLoader - rather than the raw handle/byte-parsing approach the
    /// (buggy) PowerShell module's TcAdsHelper.cs used. This is AdsClient's officially documented
    /// symbolic access pattern.
    /// </summary>
    internal static class TcAdsSymbolHelper
    {
        public static async Task<IAdsSymbolLoader> GetSymbolLoaderAsync(AdsClient client)
        {
            var loader = (IAdsSymbolLoader)SymbolLoaderFactory.Create(client, SymbolLoaderSettings.DefaultDynamic);
            await loader.GetSymbolsAsync(CancellationToken.None).ConfigureAwait(false);
            return loader;
        }

        public static async Task<DynamicSymbol> FindSymbolAsync(AdsClient client, string path)
        {
            IAdsSymbolLoader loader = await GetSymbolLoaderAsync(client).ConfigureAwait(false);
            var result = await loader.GetSymbolsAsync(CancellationToken.None).ConfigureAwait(false);

            if (!(result.Symbols[path] is DynamicSymbol symbol))
            {
                throw new ApiException($"Symbol not found: {path}", "SYMBOL_NOT_FOUND");
            }

            return symbol;
        }

        /// <summary>Converts a TwinCAT-style wildcard (MAIN.*) into a case-insensitive regex.</summary>
        public static Regex WildcardToRegex(string pattern)
        {
            string escaped = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return new Regex(escaped, RegexOptions.IgnoreCase);
        }
    }
}
