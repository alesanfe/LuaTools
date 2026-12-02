using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using LuaTools.Domain;

namespace LuaTools.Domain;


public class AuthException(string message) : Exception(message);
