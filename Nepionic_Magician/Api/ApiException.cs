using System;

namespace Nepionic_Magician.Api
{
    /// <summary>
    /// Thrown by services to signal a specific, user-facing error code.
    /// Caught centrally by HttpServer and converted into an ApiResult.Fail envelope.
    /// </summary>
    public sealed class ApiException : Exception
    {
        public string Code { get; }

        /// <summary>Optional structured detail returned as the failure envelope's data (e.g. candidate matches).</summary>
        public object Details { get; }

        public ApiException(string message, string code) : base(message)
        {
            Code = code;
        }

        public ApiException(string message, string code, object details) : base(message)
        {
            Code = code;
            Details = details;
        }
    }
}
