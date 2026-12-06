// ReSharper disable RedundantSuppressNullableWarningExpression

// ReSharper disable UnusedParameter.Local

namespace VerifyTests;

public static partial class VerifierSettings
{
    internal static SerializationSettings serialization = new();

    public static bool TryGetToString(
        object target,
        [NotNullWhen(true)] out Func<object, IReadOnlyDictionary<string, object>, AsStringResult>? toString)
    {
        if (TypeNameConverter.TryGetSimpleName(target, out var name))
        {
            toString = (_, _) => name;
            return true;
        }

        var type = target.GetType();
        if (typeToString.TryGetValue(type, out toString))
        {
            return true;
        }

        foreach (var (key, value) in typeToStringWithInheritance)
        {
            if (type.IsAssignableTo(key))
            {
                toString = value;
                return true;
            }

        }

        return false;
    }

    static Dictionary<Type, Func<object, IReadOnlyDictionary<string, object>, AsStringResult>> typeToStringWithInheritance = new()
    {
        {
            typeof(Encoding), (target, _) => ((Encoding) target).EncodingName
        },
        {
            typeof(Expression ), (target, _) => ((Expression ) target).ToString()
        }
    };

    static Dictionary<Type, Func<object, IReadOnlyDictionary<string, object>, AsStringResult>> typeToString = new()
    {
        #region typeToStringMapping

        {
            typeof(StringBuilder), (target, _) => ((StringBuilder) target).ToString()
        },
        {
            typeof(StringWriter), (target, _) => ((StringWriter) target).ToString()
        },
        {
            typeof(bool), (target, _) => ((bool) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(short), (target, _) => ((short) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(ushort), (target, _) => ((ushort) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(int), (target, _) => ((int) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(uint), (target, _) => ((uint) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(long), (target, _) => ((long) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(ulong), (target, _) => ((ulong) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(decimal), (target, _) => ((decimal) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(BigInteger), (target, _) => ((BigInteger) target).ToString(Culture.InvariantCulture)
        },
#if NET6_0_OR_GREATER
        {
            typeof(Half), (target, _) => ((Half) target).ToString(Culture.InvariantCulture)
        },
#endif
#if NET6_0_OR_GREATER
        {
            typeof(Date), (target, _) =>
            {
                var date = (Date) target;
                return date.ToString("yyyy-MM-dd", Culture.InvariantCulture);
            }
        },
        {
            typeof(Time), (target, _) =>
            {
                var time = (Time) target;
                return time.ToString("h:mm tt", Culture.InvariantCulture);
            }
        },
#endif
        {
            typeof(float), (target, _) => ((float) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(double), (target, _) => ((double) target).ToString(Culture.InvariantCulture)
        },
        {
            typeof(Guid), (target, _) => ((Guid) target).ToString()
        },
        {
            typeof(DateTime), (target, _) => DateFormatter.Convert((DateTime) target)
        },
        {
            typeof(DateTimeOffset), (target, _) => DateFormatter.Convert((DateTimeOffset) target)
        },
        {
            typeof(XmlNode), (target, _) =>
            {
                var converted = (XmlNode) target;
                var document = XDocument.Parse(converted.OuterXml);
                return new(document.ToString(), "xml");
            }
        },
        {
            typeof(XElement), (target, settings) =>
            {
                var converted = (XElement) target;
                return new(converted.ToString(), "xml");
            }
        },

        #endregion
    };

    public static void TreatAsString<T>(AsString<T>? toString = null, bool checkInheritance = false)
        where T : notnull
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        var dictionary = checkInheritance ? typeToStringWithInheritance : typeToString;
        toString ??= (target, _) => new(target.ToString()!);
        dictionary[typeof(T)] = (target, settings) => toString((T) target, settings);
    }

    internal static void Reset()
    {
        serialization = new();
        InnerVerifier.verifyHasBeenRun = false;
        DateCountingEnabled = true;
        StrictJson = false;
        scrubProjectDir = true;
        scrubSolutionDir = true;
        orderPropertiesAlphabetically = false;
        orderJsonObjects = false;
        scrubUserProfile = true;
        autoVerify = null;
        inline = null;
        inlineMaxLines = null;
        inlineApplyMaxLinesToExisting = false;
        inlineEntryPoints = null;
        InlineSwitchRecords.Reset();
        UniquePrefixDisabled = false;
        UseUniqueDirectorySplitMode = false;
        omitContentFromException = false;
        AssertOnlyEnabled = false;
        FailFastEnabled = false;
        invalidEnvironmentVariable = null;
        textDiffFormat = TextDiffFormat.Compact;
        fixNewlinesOnRead = false;
        ignoreTrailingNewline = false;
        encoding = new UTF8Encoding(true, true);
        addAttachments = true;
        excludedTargets = null;
        excludedDerivedTargets = null;
        pageText = null;
        includePage = null;
        GlobalScrubbers.Clear();
        ExtensionMappedGlobalScrubbers.Clear();
        GlobalSpanScrubbers.Clear();
        ExtensionMappedGlobalSpanScrubbers.Clear();
        EngineScrubberSet.InvalidateGlobalCache();
        GlobalIgnoredParameters = null;
        GlobalIgnoreConstructorParameters = false;
        RaisedDeletes.Reset();
    }

    public static void UseStrictJson()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        StrictJson = true;
    }

    public static bool StrictJson { get; private set; }

    internal static bool scrubProjectDir = true;

    public static void DontScrubProjectDirectory()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        scrubProjectDir = false;
    }

    internal static bool scrubSolutionDir = true;

    public static void DontScrubSolutionDirectory()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        scrubSolutionDir = false;
    }

    internal static bool scrubUserProfile = true;

    public static void DontScrubUserProfile()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        scrubUserProfile = false;
    }

    internal static bool orderPropertiesAlphabetically;

    public static void SortPropertiesAlphabetically()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        orderPropertiesAlphabetically = true;
    }

    internal static bool orderJsonObjects;

    public static void SortJsonObjects()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        orderJsonObjects = true;
    }
}