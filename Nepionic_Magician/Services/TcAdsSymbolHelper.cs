using System;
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

        /// <summary>
        /// The loaded symbol table, or SYMBOLS_UNAVAILABLE when the port has none to upload - most
        /// commonly no application on it (e.g. after a PLC Reset Origin, verified live); the
        /// result's Symbols is then null rather than empty.
        /// </summary>
        public static async Task<ISymbolCollection<ISymbol>> GetSymbolsOrThrowAsync(AdsClient client)
        {
            IAdsSymbolLoader loader = await GetSymbolLoaderAsync(client).ConfigureAwait(false);
            var result = await loader.GetSymbolsAsync(CancellationToken.None).ConfigureAwait(false);
            if (result?.Symbols == null)
            {
                throw new ApiException(
                    $"No symbols available on ADS port {client.Address?.Port} - is an application loaded on it?",
                    "SYMBOLS_UNAVAILABLE");
            }

            return result.Symbols;
        }

        public static async Task<DynamicSymbol> FindSymbolAsync(AdsClient client, string path)
        {
            ISymbolCollection<ISymbol> symbols = await GetSymbolsOrThrowAsync(client).ConfigureAwait(false);

            ISymbol found = null;
            try
            {
                found = symbols[path];
            }
            catch (Exception)
            {
                // the indexer throws for an unknown instance path - reported below
            }

            if (!(found is DynamicSymbol symbol))
            {
                throw new ApiException($"Symbol not found: {path}", "SYMBOL_NOT_FOUND");
            }

            return symbol;
        }

        /// <summary>PLC attributes on a symbol as "name" or "name=value" (e.g. "monitoring=call").</summary>
        public static System.Collections.Generic.List<string> DescribeAttributes(ISymbol symbol)
        {
            var result = new System.Collections.Generic.List<string>();
            if (symbol?.Attributes == null)
            {
                return result;
            }

            foreach (ITypeAttribute attribute in symbol.Attributes)
            {
                result.Add(string.IsNullOrEmpty(attribute.Value) ? attribute.Name : attribute.Name + "=" + attribute.Value);
            }

            return result;
        }

        /// <summary>Converts a TwinCAT-style wildcard (MAIN.*) into a case-insensitive regex.</summary>
        public static Regex WildcardToRegex(string pattern)
        {
            string escaped = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return new Regex(escaped, RegexOptions.IgnoreCase);
        }
    }
}
