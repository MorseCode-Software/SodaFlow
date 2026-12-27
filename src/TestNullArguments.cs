// The check that each public member of a package throws ArgumentNullException at the call for a
// null reference argument. The test project of each C# wrapper package links this file. The test
// projects of the core packages SodaFlow.Collections.Core and SodaFlow.Async.Core link it also.
//
// The check looks at each public or protected method and constructor, and at each parameter that
// must not be null. It calls the member with null for that parameter and a value for each other
// parameter. The member must throw ArgumentNullException that names the parameter.
//
// The check also calls each method of a public interface of the package through each visible type
// that implements it with a method that is not public. Thus, an explicit implementation is checked.
//
// The check does not look at these members:
// - The members of a delegate type. The code that makes the delegate supplies its body.
// - The constructors of an abstract type. Only a derived type can call them.
// - The methods of a public interface that only types that are not visible implement. The check
//   cannot get an instance of such a type.
//
// A parameter must not be null if all of these are true:
// - Its type is a reference type.
// - Its type is not a type parameter.
// - The nullable annotations do not permit null.
//
// A ref or in parameter is checked as the type that it refers to. An out parameter is not an
// input, thus the check gives it no value. A reference parameter whose annotations do not tell if
// null is permitted is a failure. A member that the compiler made with no nullable annotations has
// such parameters.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SodaFlow.Tests.Support;

internal static class NullArguments
{
    // The types that the check tries, in sequence, for each type parameter. A caller can add more
    // types for constraints that these types do not satisfy.
    private static readonly Type[] TypeArgumentCandidates = [typeof(object), typeof(int), typeof(string), typeof(object[])];

    // The count of the parameters that the check called with null, and each failure as a line of
    // text. No failures means that each member checks its arguments. valueFactory gives a value
    // for a type that the check cannot make itself, or null. typeArguments gives more types to try
    // for each type parameter, after the usual types.
    internal static (int Checked, List<string> Failures) Check(
        Assembly package,
        Func<Type, object?> valueFactory,
        IEnumerable<Type>? typeArguments = null)
    {
        Type[] candidates = [.. TypeArgumentCandidates, .. typeArguments ?? []];
        int count = 0;
        List<string> failures = [];

        foreach ((MethodBase member, Type? implementer) in Members(package))
        {
            string name = implementer == null ? Name(member) : $"{implementer.Name} via {Name(member)}";

            foreach (ParameterInfo parameter in member.GetParameters())
            {
                Nullability nullability = NullabilityOf(parameter);

                if (nullability == Nullability.NotKnown)
                {
                    failures.Add($"{name}({parameter.Name}): the nullable annotations do not say if null is permitted");
                }

                if (nullability != Nullability.MustNotBeNull)
                {
                    continue;
                }

                count++;

                string? failure =
                    CheckParameter(
                        member: member,
                        implementer: implementer,
                        nullParameter: parameter,
                        valueFactory: valueFactory,
                        candidates: candidates);

                if (failure != null)
                {
                    failures.Add($"{name}({parameter.Name}): {failure}");
                }
            }
        }

        return (Checked: count, Failures: failures);
    }

    // Each member to check. The implementer is null, or the type through which the check calls a
    // method of an interface.
    private static IEnumerable<(MethodBase Member, Type? Implementer)> Members(Assembly package) =>
        WrapperMethods.PublicMethods(package)
            .Concat(ProtectedMethods(package))
            .Where(static m => !m.IsAbstract)
            .Cast<MethodBase>()
            .Concat(
                package.GetTypes()
                    .Where(static t => t is { IsVisible: true, IsAbstract: false })
                    .SelectMany(static t =>
                        t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                            .Where(c => c.IsPublic || (!t.IsSealed && IsProtected(c)))))
            .Where(static m => !typeof(Delegate).IsAssignableFrom(m.DeclaringType))
            .Select(static m => (Member: m, Implementer: (Type?)null))
            .Concat(InterfaceMembers(package));

    // A code outside the package can call a protected member of a type that it can derive from.
    private static IEnumerable<MethodInfo> ProtectedMethods(Assembly package) =>
        package.GetTypes()
            .Where(static t => t is { IsVisible: true, IsSealed: false })
            .SelectMany(static t =>
                t.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(static m => IsProtected(m) && !m.IsDefined(attributeType: typeof(CompilerGeneratedAttribute), inherit: false));

    private static bool IsProtected(MethodBase member) => member.IsFamily || member.IsFamilyOrAssembly;

    // Each method of a public interface of the package, with each visible type of the package that
    // implements it with a method that is not public. A public method of the type is a member of
    // the check already.
    private static IEnumerable<(MethodBase Member, Type? Implementer)> InterfaceMembers(Assembly package) =>
        from type in package.GetTypes()
        where type is { IsVisible: true, IsAbstract: false, IsInterface: false } && !typeof(Delegate).IsAssignableFrom(type)
        from face in type.GetInterfaces()
        where face.IsVisible && face.Assembly == package
        let map = type.GetInterfaceMap(face)
        from index in Enumerable.Range(start: 0, count: map.InterfaceMethods.Length)
        where !map.InterfaceMethods[index].IsStatic && !map.TargetMethods[index].IsPublic
        select (Member: (MethodBase)map.InterfaceMethods[index], Implementer: (Type?)type);

    private static string Name(MethodBase member) =>
        $"{member.DeclaringType?.Name}.{member.Name}({string.Join(separator: ", ", values: member.GetParameters().Select(static p => p.ParameterType.Name))})";

    // A parameter that the check calls with null, one that it does not, and one whose annotations
    // do not tell. A member that the compiler made with no nullable annotations gives the third
    // value for each reference parameter. The check reports it, thus such a member does not pass
    // with no check.
    private enum Nullability
    {
        MustNotBeNull,
        CanBeNull,
        NotKnown
    }

    // A ref or in parameter has the annotations of the type that it refers to. An out parameter is
    // not an input.
    private static Nullability NullabilityOf(ParameterInfo parameter)
    {
        Type type = parameter.ParameterType;

        if (type.IsByRef)
        {
            if (parameter.IsOut)
            {
                return Nullability.CanBeNull;
            }

            type = type.GetElementType() ?? type;
        }

        if (type.IsValueType || type.IsGenericParameter || type.IsPointer)
        {
            return Nullability.CanBeNull;
        }

        return NullableFlag(parameter) switch
        {
            1 => Nullability.MustNotBeNull,
            2 => Nullability.CanBeNull,
            _ => Nullability.NotKnown
        };
    }

    // The flag of the compiler for the top-level type of the parameter: 0 for oblivious, 1 for not
    // null, and 2 for nullable. The NullableAttribute of the parameter has it. If the parameter has
    // none, the nearest NullableContextAttribute has it.
    private static byte NullableFlag(ParameterInfo parameter)
    {
        byte? own = FirstFlag(
            attributes: parameter.GetCustomAttributesData(),
            attributeName: "System.Runtime.CompilerServices.NullableAttribute");

        if (own != null)
        {
            return own.Value;
        }

        for (MemberInfo? scope = parameter.Member; scope != null; scope = scope.DeclaringType)
        {
            byte? context =
                FirstFlag(
                    attributes: scope.GetCustomAttributesData(),
                    attributeName: "System.Runtime.CompilerServices.NullableContextAttribute");

            if (context != null)
            {
                return context.Value;
            }
        }

        return 0;
    }

    private static byte? FirstFlag(IEnumerable<CustomAttributeData> attributes, string attributeName)
    {
        CustomAttributeData? attribute = attributes.FirstOrDefault(a => a.AttributeType.FullName == attributeName);

        if (attribute == null)
        {
            return null;
        }

        object? argument = attribute.ConstructorArguments[0].Value;

        return argument switch
        {
            byte flag => flag,
            IReadOnlyCollection<CustomAttributeTypedArgument> flags => flags.First().Value as byte?,
            _ => null
        };
    }

    private static string? CheckParameter(
        MethodBase member,
        Type? implementer,
        ParameterInfo nullParameter,
        Func<Type, object?> valueFactory,
        Type[] candidates)
    {
        Type? targetType =
            implementer is { IsGenericTypeDefinition: true }
                ? MakeConcreteType(type: implementer, candidates: candidates)
                : implementer;

        MethodBase? concrete =
            implementer == null ? MakeConcrete(member: member, candidates: candidates)
            : targetType == null ? null
            : InterfaceMethodOf(type: targetType, method: member, candidates: candidates);

        if (concrete == null)
        {
            return "no type arguments satisfy the constraints";
        }

        targetType ??= concrete.DeclaringType;

        ParameterInfo[] parameters = concrete.GetParameters();
        object?[] arguments = new object?[parameters.Length];

        for (int i = 0; i < parameters.Length; i++)
        {
            ParameterInfo parameter = parameters[i];

            // An out parameter gets no value. A ref or in parameter gets a value of the type that it
            // refers to.
            if (i == nullParameter.Position || parameter.IsOut)
            {
                continue;
            }

            Type type = parameter.ParameterType.IsByRef
                ? parameter.ParameterType.GetElementType() ?? parameter.ParameterType
                : parameter.ParameterType;

            object? value = Value(type: type, valueFactory: valueFactory);

            if (value == null)
            {
                return $"no value for the parameter {parameter.Name} of the type {type}";
            }

            arguments[i] = value;
        }

        object? target = null;

        if (concrete is MethodInfo { IsStatic: false })
        {
            target = targetType == null ? null : Value(type: targetType, valueFactory: valueFactory);

            if (target == null)
            {
                return $"no instance of {targetType}";
            }
        }

        Exception? thrown = null;

        try
        {
            object? result = concrete is ConstructorInfo constructor
                ? constructor.Invoke(arguments)
                : concrete.Invoke(obj: target, parameters: arguments);

            DisposeQuietly(result);
        }
        catch (TargetInvocationException e)
        {
            thrown = e.InnerException;
        }
        finally
        {
            DisposeQuietly(target);

            foreach (object? argument in arguments)
            {
                DisposeQuietly(argument);
            }
        }

        if (thrown is ArgumentNullException argumentNull && argumentNull.ParamName == nullParameter.Name)
        {
            return null;
        }

        return thrown == null
            ? "no exception"
            : $"{thrown.GetType().Name}{(thrown is ArgumentException a ? $" for {a.ParamName}" : string.Empty)}";
    }

    // A member that does not check its arguments can give an object that holds a null, which
    // throws when the check disposes it. The check reports the member for the null, thus it
    // ignores that exception.
    private static void DisposeQuietly(object? value)
    {
        try
        {
            (value as IDisposable)?.Dispose();
        }
        catch (NullReferenceException)
        {
            // See the comment of the method.
        }
    }

    // The method of the interface, as the type implements it, with type arguments.
    private static MethodInfo? InterfaceMethodOf(Type type, MemberInfo method, Type[] candidates)
    {
        if (method.DeclaringType is not { } face)
        {
            return null;
        }

        Type? concreteFace =
            face.IsGenericType
                ? type.GetInterfaces()
                    .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == face.GetGenericTypeDefinition())
                : face;

        MethodInfo? concrete =
            concreteFace?.GetMethods()
                .FirstOrDefault(m => m.MetadataToken == method.MetadataToken && m.Module == method.Module);

        return concrete is { IsGenericMethodDefinition: true }
            ? MakeConcreteMethod(method: concrete, candidates: candidates)
            : concrete;
    }

    private static MethodBase? MakeConcrete(MethodBase member, Type[] candidates)
    {
        Type? declaringType = member.DeclaringType;

        if (declaringType is { IsGenericTypeDefinition: true })
        {
            Type? concreteType = MakeConcreteType(type: declaringType, candidates: candidates);

            if (concreteType == null)
            {
                return null;
            }

            MethodBase? concreteMember =
                MethodBase.GetMethodFromHandle(handle: member.MethodHandle, declaringType: concreteType.TypeHandle);

            if (concreteMember == null)
            {
                return null;
            }

            member = concreteMember;
        }

        if (member is MethodInfo { IsGenericMethodDefinition: true } method)
        {
            return MakeConcreteMethod(method: method, candidates: candidates);
        }

        return member;
    }

    private static Type? MakeConcreteType(Type type, Type[] candidates)
    {
        foreach (Type[] arguments in Combinations(count: type.GetGenericArguments().Length, candidates: candidates))
        {
            try
            {
                return type.MakeGenericType(arguments);
            }
            catch (ArgumentException)
            {
                // The constraints do not accept these type arguments. Try the next.
            }
        }

        return null;
    }

    private static MethodInfo? MakeConcreteMethod(MethodInfo method, Type[] candidates)
    {
        foreach (Type[] arguments in Combinations(count: method.GetGenericArguments().Length, candidates: candidates))
        {
            try
            {
                return method.MakeGenericMethod(arguments);
            }
            catch (ArgumentException)
            {
                // The constraints do not accept these type arguments. Try the next.
            }
        }

        return null;
    }

    private static IEnumerable<Type[]> Combinations(int count, Type[] candidates)
    {
        if (count == 0)
        {
            yield return [];

            yield break;
        }

        foreach (Type[] rest in Combinations(count: count - 1, candidates: candidates))
        {
            foreach (Type candidate in candidates)
            {
                yield return [candidate, .. rest];
            }
        }
    }

    // A value of the type that is not null, or null if the check cannot make one.
    private static object? Value(Type type, Func<Type, object?> valueFactory)
    {
        object? fromFactory = valueFactory(type);

        if (fromFactory != null)
        {
            return fromFactory;
        }

        if (type.IsValueType)
        {
            return Activator.CreateInstance(type);
        }

        if (type == typeof(object))
        {
            return new object();
        }

        if (type == typeof(string))
        {
            return "value";
        }

        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return Delegate(type);
        }

        if (type.IsArray && type.GetElementType() is { } elementType)
        {
            return Array.CreateInstance(elementType: elementType, length: 0);
        }

        if (type is { IsInterface: true, IsGenericType: true } && type.GetGenericArguments().Length == 1)
        {
            Array empty = Array.CreateInstance(elementType: type.GetGenericArguments()[0], length: 0);

            if (type.IsInstanceOfType(empty))
            {
                return empty;
            }
        }

        if (type.IsGenericType)
        {
            Type definition = type.GetGenericTypeDefinition();
            Type argument = type.GetGenericArguments()[0];
            object? argumentDefault = argument.IsValueType ? Activator.CreateInstance(argument) : null;

            // A cell sink is also the value for the covariant interface of a cell.
            if (definition == typeof(Cell<>) || definition == typeof(CellSink<>) || definition == typeof(ICell<>))
            {
                return Invoke(type: typeof(Cell), name: nameof(Cell.CreateSink), typeArgument: argument, argumentDefault);
            }

            if (definition == typeof(Behavior<>) || definition == typeof(BehaviorSink<>))
            {
                return Invoke(type: typeof(Behavior), name: nameof(Behavior.CreateSink), typeArgument: argument, argumentDefault);
            }

            if (definition == typeof(Stream<>) || definition == typeof(StreamSink<>))
            {
                return Invoke(type: typeof(Stream), name: nameof(Stream.CreateSink), typeArgument: argument);
            }

#pragma warning disable CS0618 // The check covers the obsolete sink until its removal.
            if (definition == typeof(CellStreamSink<>))
            {
                return Invoke(type: typeof(Cell), name: nameof(Cell.CreateStreamSink), typeArgument: argument);
            }
#pragma warning restore CS0618 // The check covers the obsolete sink until its removal.

            if (definition == typeof(LazySample<>))
            {
                return Invoke(
                    type: typeof(LazySample),
                    name: nameof(LazySample.Defer),
                    typeArgument: argument,
                    Delegate(typeof(Func<>).MakeGenericType(argument)));
            }

            if (definition == typeof(IEqualityComparer<>))
            {
                return typeof(EqualityComparer<>).MakeGenericType(argument).GetProperty("Default")?.GetValue(null);
            }

            if (definition == typeof(IComparer<>))
            {
                return typeof(Comparer<>).MakeGenericType(argument).GetProperty("Default")?.GetValue(null);
            }
        }

        if (type == typeof(IListener))
        {
            return Listener.Empty;
        }

        ConstructorInfo? parameterless = type.GetConstructor(Type.EmptyTypes);

        return type.IsAbstract || parameterless == null ? null : parameterless.Invoke([]);
    }

    private static object? Invoke(IReflect type, string name, Type typeArgument, params object?[] arguments) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == name && m.GetParameters().Length == arguments.Length)
            .MakeGenericMethod(typeArgument)
            .Invoke(obj: null, parameters: arguments);

    // A delegate of the type that returns the default value of its return type.
    private static Delegate Delegate(Type type)
    {
        MethodInfo invoke = type.GetMethod("Invoke") ??
            throw new ArgumentException(message: $"{type} has no Invoke method.", paramName: nameof(type));

        ParameterExpression[] parameters = [.. invoke.GetParameters().Select(static p => Expression.Parameter(p.ParameterType))];
        Expression body = invoke.ReturnType == typeof(void) ? Expression.Empty() : Expression.Default(invoke.ReturnType);

        return Expression.Lambda(delegateType: type, body: body, parameters: parameters).Compile();
    }
}
