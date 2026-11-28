using System;
using System.Collections.Generic;
using System.Linq;

namespace Supervertaler.Trados.Settings
{
    /// <summary>What the person answered when asked which bank a write goes to.</summary>
    internal enum NoBankAnswer
    {
        Cancel,
        /// <summary>Create the bank named after the project, or use it if it exists.</summary>
        ProjectBank,
        /// <summary>An existing bank, named in <see cref="NoBankReply.Bank"/>.</summary>
        Existing
    }

    internal sealed class NoBankReply
    {
        public NoBankAnswer Answer;
        public string Bank;

        public static readonly NoBankReply Cancelled = new NoBankReply { Answer = NoBankAnswer.Cancel };
    }

    /// <summary>What the question offers: the project's own bank name (null when
    /// none can be made from the project name) and the banks to pick from.</summary>
    internal sealed class NoBankOffer
    {
        public string ProjectName;
        public string ProjectBank;
        public bool ProjectBankExists;
        public List<string> Existing = new List<string>();
    }

    /// <summary>
    /// The bank a write from the plugin's own UI goes to when none may be chosen:
    /// the chosen one, or the one the person picks now. Never <c>default</c> by
    /// fallback (see <see cref="UserDataPath.BankToWriteTo"/>) and never
    /// <c>_shared</c> without the person picking it somewhere that says so.
    /// </summary>
    internal static class ProjectBankChoice
    {
        /// <summary>
        /// Returns the bank to write to, or null when nothing may be written:
        /// the person cancelled (<paramref name="error"/> null) or the bank could
        /// not be made (<paramref name="error"/> says why). <paramref name="ask"/>
        /// is called only when no bank is chosen. The caller switches the active
        /// bank to the result when it differs.
        /// </summary>
        internal static string Resolve(string activeSetting, string projectName,
            Func<NoBankOffer, NoBankReply> ask, out string error)
        {
            error = null;
            var chosen = UserDataPath.BankToWriteTo(activeSetting);
            if (chosen != null) return chosen;

            var offer = Offer(projectName);
            var reply = ask(offer) ?? NoBankReply.Cancelled;

            switch (reply.Answer)
            {
                case NoBankAnswer.ProjectBank:
                    if (string.IsNullOrEmpty(offer.ProjectBank))
                    {
                        error = "No memory bank name can be made from the project name. Choose an existing bank instead.";
                        return null;
                    }
                    if (offer.ProjectBankExists) return offer.ProjectBank;
                    if (!UserDataPath.TryCreateMemoryBank(offer.ProjectBank, out var made, out var why))
                    {
                        error = "Could not create memory bank \"" + offer.ProjectBank + "\": " + why;
                        return null;
                    }
                    return made;

                case NoBankAnswer.Existing:
                    var name = (reply.Bank ?? "").Trim();
                    var match = offer.Existing.FirstOrDefault(b => string.Equals(b, name, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                    {
                        error = name.Length == 0
                            ? "No memory bank was chosen."
                            : "There is no memory bank named \"" + name + "\".";
                        return null;
                    }
                    return match;

                default:
                    return null;
            }
        }

        /// <summary>The project's bank name and the existing banks, <c>_shared</c>
        /// left out: it is loaded for every job, so a project's files never go
        /// there by this route.</summary>
        internal static NoBankOffer Offer(string projectName)
        {
            var banks = UserDataPath.ListMemoryBanks() ?? new List<string>();
            var offer = new NoBankOffer
            {
                ProjectName = projectName,
                Existing = banks.Where(b => !string.IsNullOrWhiteSpace(b) && !UserDataPath.IsSharedBankName(b)).ToList()
            };

            string slug = null;
            try { slug = UserDataPath.SanitizeBankName(projectName ?? ""); } catch { }
            if (!string.IsNullOrEmpty(slug) && !UserDataPath.IsSharedBankName(slug))
            {
                offer.ProjectBank = slug;
                offer.ProjectBankExists = offer.Existing.Any(b => string.Equals(b, slug, StringComparison.Ordinal));
            }
            return offer;
        }
    }
}
