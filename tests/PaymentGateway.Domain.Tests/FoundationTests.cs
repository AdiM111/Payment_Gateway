using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Events;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.Rules;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Domain.Tests;

public sealed class FoundationTests
{
    [Fact]
    public void Entities_WithSameNonDefaultId_ShouldBeEqual()
    {
        var id = Guid.NewGuid();
        var first = new TestEntity(id, "A");
        var second = new TestEntity(id, "B");

        Assert.Equal(first, second);
        Assert.True(first == second);
    }

    [Fact]
    public void Entities_WithDefaultId_ShouldNotBeEqual()
    {
        var first = new TestEntity(Guid.Empty, "A");
        var second = new TestEntity(Guid.Empty, "A");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void RaiseAndClearDomainEvents_ShouldTrackAndResetEvents()
    {
        var entity = new TestEntity(Guid.NewGuid(), "Sample");
        entity.TriggerSampleEvent();

        Assert.Single(entity.DomainEvents);

        entity.ClearDomainEvents();

        Assert.Empty(entity.DomainEvents);
    }

    [Fact]
    public void CheckRule_WhenBroken_ShouldThrowBusinessRuleValidationException()
    {
        var entity = new TestEntity(Guid.NewGuid(), "Sample");

        var exception = Assert.Throws<BusinessRuleValidationException>(() =>
            entity.Enforce(new AlwaysBrokenRule()));

        Assert.Equal("test_rule_broken", exception.Code);
        Assert.Equal("Rule invariant violated.", exception.Message);
    }

    [Fact]
    public void ValueObjects_WithMatchingComponents_ShouldUseStructuralEquality()
    {
        var first = new TestAmount(1500, "USD");
        var second = new TestAmount(1500, "USD");
        var third = new TestAmount(1500, "EUR");

        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.NotEqual(first, third);
    }

    private sealed class TestEntity : AggregateRoot<Guid>
    {
        public string Name { get; }

        public TestEntity(Guid id, string name)
        {
            Id = id;
            Name = name;
            CreatedAtUtc = DateTimeOffset.UtcNow;
        }

        public void TriggerSampleEvent() => RaiseDomainEvent(new TestDomainEvent(Id));

        public void Enforce(IBusinessRule rule) => CheckRule(rule);
    }

    private sealed record TestDomainEvent(Guid EntityId) : DomainEvent;

    private sealed class AlwaysBrokenRule : IBusinessRule
    {
        public string Code => "test_rule_broken";
        public string Message => "Rule invariant violated.";
        public bool IsBroken() => true;
    }

    private sealed class TestAmount : ValueObject
    {
        public long MinorUnits { get; }
        public string Currency { get; }

        public TestAmount(long minorUnits, string currency)
        {
            MinorUnits = minorUnits;
            Currency = currency;
        }

        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return MinorUnits;
            yield return Currency;
        }
    }
}
