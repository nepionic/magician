namespace Nepionic_Magician.Api
{
    public sealed class ApiResult
    {
        public bool Success { get; set; }
        public object Data { get; set; }
        public ApiError Error { get; set; }

        public static ApiResult Ok(object data = null)
        {
            return new ApiResult { Success = true, Data = data ?? new object() };
        }

        public static ApiResult Fail(string message, string code, object data = null)
        {
            return new ApiResult
            {
                Success = false,
                Error = new ApiError { Message = message, Code = code },
                Data = data
            };
        }
    }
}
