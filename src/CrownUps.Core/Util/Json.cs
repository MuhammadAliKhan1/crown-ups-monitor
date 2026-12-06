using System.Text;
using System.Web.Script.Serialization;

namespace CrownUps.Core.Util
{
    /// <summary>JSON helpers built on the serializer included with .NET Framework (no extra libraries).</summary>
    public static class Json
    {
        private static JavaScriptSerializer Create() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };

        public static string Serialize(object value, bool indent = false)
        {
            string json = Create().Serialize(value);
            return indent ? Indent(json) : json;
        }

        /// <summary>Returns dictionaries, object[] arrays and primitives.</summary>
        public static object Deserialize(string json) => Create().DeserializeObject(json);

        public static T Deserialize<T>(string json) => Create().Deserialize<T>(json);

        private static string Indent(string json)
        {
            var sb = new StringBuilder();
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                    else if (c == '"') inString = false;
                    continue;
                }
                switch (c)
                {
                    case '"': inString = true; sb.Append(c); break;
                    case '{':
                    case '[': sb.Append(c).Append('\n').Append(' ', ++depth * 2); break;
                    case '}':
                    case ']': sb.Append('\n').Append(' ', --depth * 2).Append(c); break;
                    case ',': sb.Append(c).Append('\n').Append(' ', depth * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
