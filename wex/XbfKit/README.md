# XbfKit (third-party, MIT)

The source of XbfKit 0.4.0 (https://github.com/0x5bfa/XbfKit, commit fcfdf4bffbc45fa4957a02c9739d6781a8537c30, folder
`XbfKit/`; `LICENSE.txt` here), carried because the package has no newer version. Changed by WineExplorer:

- `Decompilation/Xbf2Decompiler.cs`: an enum constant above 0x7FFFFFFF no longer fails the whole page (`checked` to
  `unchecked`; pages of the Microsoft Store).
