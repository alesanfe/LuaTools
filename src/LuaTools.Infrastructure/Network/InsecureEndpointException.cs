using System.Net;
using System.Net.Http;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;


/// <summary>Thrown when an insecure endpoint or redirect is refused.</summary>
public sealed class InsecureEndpointException(string message) : Exception(message);
