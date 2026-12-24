// A WPF project leaves System.IO out of its implicit usings, because
// System.Windows.Shapes.Path would collide with System.IO.Path. We want the IO
// types everywhere and never draw a Shapes.Path in code, so the alias settles
// it once here instead of in every file.
global using System.IO;
global using Path = System.IO.Path;
