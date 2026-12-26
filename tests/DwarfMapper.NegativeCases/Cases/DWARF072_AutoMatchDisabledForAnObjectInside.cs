// SPDX-License-Identifier: GPL-2.0-only
// CASE: An explicit-only mapper asking for a member of an object inside
// WHY:  Mapping `Role` says that the object is mapped, and nothing of what is in it. A directive on the method is about the
//       method's own object, so the message has to give the form that names the other pair, and where it stands.
// EXPECT: DWARF072, DWARF078
// EXPECT-MESSAGE DWARF072: 'IsAdmin' of 'Role'
// EXPECT-MESSAGE DWARF072: [MapProperty<RoleRequest, Role>("IsAdmin", "IsAdmin")]
// EXPECT-MESSAGE DWARF072: skip it in every map into 'Role' with [MapIgnore<Role>("IsAdmin")], on the mapper class
// EXPECT-CS: CS8795

using DwarfMapper;

namespace Demo;

public class RoleRequest
{
    public bool IsAdmin { get; set; }
}

public class Role
{
    public bool IsAdmin { get; set; }
}

public class UserUpdateRequest
{
    public RoleRequest Role { get; set; } = new();
}

public class User
{
    public Role Role { get; set; } = new();
}

[DwarfMapper(AutoMatchMembers = false)]
public partial class M
{
    [MapProperty(nameof(UserUpdateRequest.Role), nameof(User.Role))]
    public partial User Map(UserUpdateRequest source);
}
