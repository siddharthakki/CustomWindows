// WPF projects leave System.IO out of implicit usings (it clashes with System.Windows.Shapes.Path).
// Quay never imports System.Windows.Shapes wholesale, so it is safe here.
global using System.IO;
