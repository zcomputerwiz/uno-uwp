// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
// Also compiled into WinmdGen.
using System.Security.Cryptography;
using System.Text;

namespace XamlShim.Abi;

/* the IID of a parameterized WinRT interface or delegate (pinterface signature, SHA-1 name-based GUID) */
public static class PInterface
{
    static readonly byte[] Namespace = [0x11, 0xf4, 0x7a, 0xd5, 0x7b, 0x73, 0x42, 0xc0, 0xab, 0xae, 0x87, 0x8b, 0x1e, 0x16, 0xad, 0xee];

    public static Guid Iid(string signature)
    {
        var data = Namespace.Concat(Encoding.UTF8.GetBytes(signature)).ToArray();
        var h = SHA1.HashData(data);
        h[6] = (byte)((h[6] & 0x0f) | 0x50);
        h[8] = (byte)((h[8] & 0x3f) | 0x80);
        return new Guid((uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]), (ushort)(h[4] << 8 | h[5]), (ushort)(h[6] << 8 | h[7]),
                        h[8], h[9], h[10], h[11], h[12], h[13], h[14], h[15]);
    }

    public static string Sig(Guid g) => "{" + g.ToString("D") + "}";
}
