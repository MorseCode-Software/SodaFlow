using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The operations available on a <see cref="LoopedCell{T}" />.
/// </summary>
[PublicAPI]
public static class LoopedCellExtensionMethods
{
    /// <summary>
    ///     Return a reference to this <see cref="LoopedCell{T}" /> as a
    ///     <see cref="Cell{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the looped cell.</typeparam>
    /// <param name="cellLoop">The looped cell.</param>
    /// <returns>
    ///     A reference to this <see cref="LoopedCell{T}" /> as a
    ///     <see cref="Cell{T}" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellLoop" /> is null.
    /// </exception>
    public static Cell<T> AsCell<T>(this LoopedCell<T> cellLoop)
    {
        ThrowHelper.ThrowIfNull(argument: cellLoop, paramName: nameof(cellLoop));

        return cellLoop;
    }
}
