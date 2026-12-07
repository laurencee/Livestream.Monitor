using System;
using System.Collections.Immutable;

namespace ExternalAPIs
{
    public class TopStreamQuery : PagedQuery, IEquatable<TopStreamQuery>
    {
        public TopStreamQuery()
        {
            Take = 10;
        }

        public ImmutableArray<string> GameNames { get; init; } = [];
        public ImmutableArray<string> Languages { get; init; } = [];

        public bool Equals(TopStreamQuery other) =>
            other is not null && base.Equals(other) && GameNames.AsSpan().SequenceEqual(other.GameNames.AsSpan()) &&
            Languages.AsSpan().SequenceEqual(other.Languages.AsSpan());

        public override bool Equals(object obj) => obj is TopStreamQuery other && other.GetType() == GetType() && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(base.GetHashCode());
            foreach (var name in GameNames) hash.Add(name);
            foreach (var language in Languages) hash.Add(language);

            return hash.ToHashCode();
        }
    }
}
