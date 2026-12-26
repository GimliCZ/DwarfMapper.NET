// SPDX-License-Identifier: GPL-2.0-only

using Xunit;

namespace DwarfMapper.IntegrationTests
{
    // The trust-boundary guard, proven at run time.
//
// Mass assignment (OWASP API6): an untrusted input whose field names line up with a domain entity silently
// over-posts protected fields. With DwarfMapper's default by-name auto-matching, `IsAdmin` from the input would
// be copied straight onto the entity. Under [DwarfMapper(AutoMatchMembers = false)] nothing is auto-wired — the
// developer maps only the fields a request is allowed to change, and the protected field is ignored, so no
// value from the untrusted input can reach it regardless of what the attacker sends.
//
// A generator test proves DWARF072 fires; this proves the actual behaviour: the protected field keeps the
// entity's own value, not the attacker's.

    public sealed class AccountUpdateInput
    {
        public string DisplayName { get; set; } = "";

        public bool IsAdmin { get; set; }

        public decimal Balance { get; set; }
    }

    public sealed class AccountEntity
    {
        public string DisplayName { get; set; } = "";

        public bool IsAdmin { get; set; }

        public decimal Balance { get; set; }
    }

    [DwarfMapper(AutoMatchMembers = false)]
    [MapIgnore("IsAdmin")]
    [MapIgnore("Balance")]
    public partial class AccountUpdateMapper
    {
        // Only DisplayName is mappable from an untrusted update. IsAdmin and Balance are protected: ignored, so
        // the request cannot touch them.
        [MapProperty(nameof(AccountUpdateInput.DisplayName), nameof(AccountEntity.DisplayName))]
        public partial AccountEntity Map(AccountUpdateInput input);

        // The same boundary on the update path — a PATCH onto an entity that is already stored. The class-level
        // ignores reach this method too, so the protected fields keep the entity's own values.
        [MapProperty(nameof(AccountUpdateInput.DisplayName), nameof(AccountEntity.DisplayName))]
        public partial void Update(AccountUpdateInput input, AccountEntity entity);
    }

    public sealed class TransferInput
    {
        public string Note { get; set; } = "";

        public AccountUpdateInput Account { get; set; } = new();
    }

    public sealed class TransferEntity
    {
        public string Note { get; set; } = "";

        public AccountEntity Account { get; set; } = new();
    }

    // The same two types inside other ones. No method of this class maps them, so what is said of them names their pair.
    [DwarfMapper(AutoMatchMembers = false)]
    [MapProperty<AccountUpdateInput, AccountEntity>(nameof(AccountUpdateInput.DisplayName), nameof(AccountEntity.DisplayName))]
    [MapIgnore<AccountEntity>(nameof(AccountEntity.IsAdmin))]
    [MapIgnore<AccountEntity>(nameof(AccountEntity.Balance))]
    public partial class TransferMapper
    {
        [MapProperty(nameof(TransferInput.Note), nameof(TransferEntity.Note))]
        [MapProperty(nameof(TransferInput.Account), nameof(TransferEntity.Account))]
        public partial TransferEntity Map(TransferInput input);
    }

    public class MassAssignmentGuardRuntimeTests
    {
        [Fact]
        public void An_object_inside_another_one_takes_what_its_pair_names_and_nothing_else()
        {
            var entity = new TransferMapper().Map(new TransferInput
            {
                Note = "rent",
                Account = new AccountUpdateInput
                {
                    DisplayName = "Mallory",
                    IsAdmin = true,
                    Balance = 1_000_000m
                }
            });

            Assert.Equal(("rent", "Mallory", false, 0m), (entity.Note, entity.Account.DisplayName, entity.Account.IsAdmin, entity.Account.Balance));
        }

        [Fact]
        public void A_protected_field_cannot_be_over_posted_from_untrusted_input()
        {
            // The attacker sets everything they can.
            var hostile = new AccountUpdateInput
            {
                DisplayName = "Mallory",
                IsAdmin = true,
                Balance = 1_000_000m
            };

            var entity = new AccountUpdateMapper().Map(hostile);

            // The one allowed field flows.
            Assert.Equal("Mallory", entity.DisplayName);

            // The protected fields do NOT — they keep the freshly-constructed entity's defaults, not the
            // attacker's values. IsAdmin=true and Balance=1,000,000 never reach the entity.
            Assert.False(entity.IsAdmin);
            Assert.Equal(0m, entity.Balance);
            Assert.NotEqual(hostile.IsAdmin, entity.IsAdmin);
            Assert.NotEqual(hostile.Balance, entity.Balance);
        }

        [Fact]
        public void An_update_from_untrusted_input_keeps_the_stored_protected_values()
        {
            // The realistic shape: the request lands on an entity that already holds protected values of its own.
            // Its balance differs from the attacker's value AND from the default, so "kept" cannot pass for "reset".
            var stored = new AccountEntity
            {
                DisplayName = "Alice",
                IsAdmin = false,
                Balance = 250m
            };
            var hostile = new AccountUpdateInput
            {
                DisplayName = "Mallory",
                IsAdmin = true,
                Balance = 1_000_000m
            };

            new AccountUpdateMapper().Update(hostile, stored);

            Assert.Equal("Mallory", stored.DisplayName);
            Assert.False(stored.IsAdmin);
            Assert.Equal(250m, stored.Balance);
        }
    }
}
