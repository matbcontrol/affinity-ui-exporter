using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace AffinityUIExporter.Editor.Tests
{
    public class MiniJsonTests
    {
        [Test]
        public void ParsesObjectsArraysAndScalars()
        {
            var o = (Dictionary<string, object>)MiniJson.Parse("{\"a\": 1.5, \"b\": [true, false, null], \"c\": {\"d\": \"x\"}}");
            Assert.That(J.Num(o, "a"), Is.EqualTo(1.5f));
            var b = J.Arr(o, "b");
            Assert.That(b, Is.EqualTo(new object[] { true, false, null }));
            Assert.That(J.Str(J.Obj(o, "c"), "d"), Is.EqualTo("x"));
        }

        [Test]
        public void ParsesEscapes()
        {
            var o = (Dictionary<string, object>)MiniJson.Parse("{\"s\": \"line\\nbreak \\\"q\\\" \\u00e9 \\\\\"}");
            Assert.That(J.Str(o, "s"), Is.EqualTo("line\nbreak \"q\" é \\"));
        }

        [Test]
        public void ParsesNumbersInvariantly()
        {
            var o = (Dictionary<string, object>)MiniJson.Parse("{\"n\": -1.25e2, \"i\": 42}");
            Assert.That(J.Num(o, "n"), Is.EqualTo(-125f));
            Assert.That(J.Num(o, "i"), Is.EqualTo(42f));
        }

        [Test]
        public void AccessorsReturnFallbacksForMissingKeys()
        {
            var o = (Dictionary<string, object>)MiniJson.Parse("{}");
            Assert.That(J.Str(o, "missing", "fallback"), Is.EqualTo("fallback"));
            Assert.That(J.Num(o, "missing", 7f), Is.EqualTo(7f));
            Assert.That(J.Obj(o, "missing"), Is.Null);
            Assert.That(J.Has(o, "missing"), Is.False);
        }

        [Test]
        public void RejectsTrailingData()
        {
            Assert.Throws<FormatException>(() => MiniJson.Parse("{} x"));
        }
    }
}
