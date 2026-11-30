Console.WriteLine("== Imaging ==");  ImagingTests.Run();
Console.WriteLine("== Audio ==");    AudioTests.Run();
Console.WriteLine("== Ressources ==");  ResourceTests.Run();
Console.WriteLine("== Interface (ViewModels) =="); PresentationTests.Run();
Console.WriteLine("== Interface WPF (XAML) =="); XamlTests.Run();
Console.WriteLine("== Extensibilité =="); ExtensibilityTests.Run();
Console.WriteLine("== Performances =="); PerformanceTests.Run();
Console.WriteLine(T.Fails == 0 ? $"TOUS LES TESTS PASSENT ({T.Passed})" : $"{T.Fails} ECHEC(S) sur {T.Passed + T.Fails}");
return T.Fails == 0 ? 0 : 1;
