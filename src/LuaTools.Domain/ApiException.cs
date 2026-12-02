using System.Net;

namespace LuaTools.Domain;

/// <summary>HTTP call failed at the API level: carries the status when the server answered at all.</summary>
public class ApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}
