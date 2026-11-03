using System.Reflection;

namespace Tests;

/// <summary>
/// The store rebuilds an event through its constructor, matching parameters to the stored properties by name: an event whose
/// constructor does not mirror its properties, name for name and type for type, would come back with defaults where the
/// stream holds values. Every event in the domain is held to it here, so a new one cannot slip.
/// </summary>
public class EventShapeTests
{
    private static IEnumerable<Type> Events =>
        typeof(Domain.Events.MachineRentingV1).Assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract && typeof(Evento.Event).IsAssignableFrom(t));

    [Test]
    public void Every_events_constructor_mirrors_its_properties_name_for_name()
    {
        var events = Events.ToList();
        Assert.That(events, Has.Count.EqualTo(3));
        Assert.Multiple(() =>
        {
            foreach (var evt in events)
            {
                var constructors = evt.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                Assert.That(constructors, Has.Length.EqualTo(1), $"{evt.Name}: one constructor, the one the store rebuilds through");
                var properties = evt.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var parameter in constructors[0].GetParameters())
                {
                    Assert.That(properties.ContainsKey(parameter.Name!), Is.True, $"{evt.Name}: parameter {parameter.Name} has no property");
                    Assert.That(properties[parameter.Name!].PropertyType, Is.EqualTo(parameter.ParameterType), $"{evt.Name}: {parameter.Name}");
                }
                foreach (var property in properties.Values.Where(p => p.Name != "Metadata"))
                    Assert.That(constructors[0].GetParameters().Select(p => p.Name!.ToLowerInvariant()), Does.Contain(property.Name.ToLowerInvariant()),
                        $"{evt.Name}: property {property.Name} is not set by the constructor and would come back empty");
            }
        });
    }
}
