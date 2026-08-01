using System.Threading.Tasks;
using Nepionic_Magician.Api;

namespace Nepionic_Magician.Http
{
    public delegate Task<ApiResult> RouteHandler(RouteContext context);
}
