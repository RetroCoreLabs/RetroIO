//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// How each disc of econet-config.json <c>Discs</c> fared when the Econet file server opened them: open, or the
/// problem that kept it closed (volume missing, folder unreadable), and whether the default disc is one of them.
/// The management API shows it on the disc's row of the Econet settings window (Ronny, 2026-12-26).
/// </summary>
/// <remarks>
/// One object for the whole RetroServer; written when the discs are opened and read by the management API.
/// </remarks>
public sealed class EconetDiscStates
{
    private readonly object _gate = new object();
    private EconetDiscState[] _discs = Array.Empty<EconetDiscState>();
    private string _problem = string.Empty;

    /// <summary>
    /// Gets the discs as they were last opened, in the order of the settings file.
    /// </summary>
    /// <returns>
    /// A copy of the list.
    /// </returns>
    public EconetDiscState[] Discs()
    {
        lock (_gate)
        {
            EconetDiscState[] copy = new EconetDiscState[_discs.Length];
            Array.Copy(_discs, copy, _discs.Length);
            return copy;
        }
    }

    /// <summary>
    /// Gets the problem of the disc set as a whole (the default disc is not one of the discs, or it could not be
    /// opened), or an empty text when there is none. With a problem here the Econet file server does not start.
    /// </summary>
    public string Problem
    {
        get
        {
            lock (_gate)
            {
                return _problem;
            }
        }
    }

    /// <summary>
    /// Sets the result of one opening of the discs.
    /// </summary>
    /// <param name="discs">
    /// Each disc and its problem.
    /// </param>
    /// <param name="problem">
    /// The problem of the set as a whole, or an empty text.
    /// </param>
    public void Set(EconetDiscState[] discs, string problem)
    {
        ArgumentNullException.ThrowIfNull(discs);
        lock (_gate)
        {
            _discs = discs;
            _problem = problem ?? string.Empty;
        }
    }

    /// <summary>
    /// Works out the problem of the disc set as a whole: the default disc must be one of the discs, and it must
    /// have opened.
    /// </summary>
    /// <param name="discs">
    /// The discs as opened.
    /// </param>
    /// <param name="defaultDisc">
    /// The default disc name from the settings (econet-config.json <c>DiscName</c>).
    /// </param>
    /// <returns>
    /// The problem in plain words, or an empty text when there is none.
    /// </returns>
    public static string DefaultDiscProblem(EconetDiscState[] discs, string defaultDisc)
    {
        ArgumentNullException.ThrowIfNull(discs);
        string names = string.Empty;
        for (int i = 0; i < discs.Length; i++)
        {
            if (string.Equals(discs[i].Name, defaultDisc, StringComparison.OrdinalIgnoreCase))
            {
                return discs[i].Problem.Length == 0
                    ? string.Empty
                    : $"The default disc '{defaultDisc}' could not be opened: {discs[i].Problem}";
            }

            names += (names.Length == 0 ? string.Empty : ", ") + discs[i].Name;
        }

        return $"The default disc '{defaultDisc}' is not one of the Econet discs ({names}). Pick one of them as the default disc in the Econet settings.";
    }
}

/// <summary>
/// One disc of econet-config.json <c>Discs</c> and how it fared when it was opened.
/// </summary>
public sealed class EconetDiscState
{
    /// <summary>
    /// Creates the state.
    /// </summary>
    /// <param name="index">
    /// The disc number, 0 to 15.
    /// </param>
    /// <param name="name">
    /// The disc name the BBC sees.
    /// </param>
    /// <param name="source">
    /// What the disc is made from: the volume id, or the provider and folder.
    /// </param>
    /// <param name="problem">
    /// Why the disc could not be opened, or an empty text when it opened.
    /// </param>
    public EconetDiscState(int index, string name, string source, string problem)
    {
        Index = index;
        Name = name ?? string.Empty;
        Source = source ?? string.Empty;
        Problem = problem ?? string.Empty;
    }

    /// <summary>
    /// Gets the disc number.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the disc name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets what the disc is made from.
    /// </summary>
    public string Source { get; }

    /// <summary>
    /// Gets why the disc could not be opened, or an empty text when it opened.
    /// </summary>
    public string Problem { get; }
}
