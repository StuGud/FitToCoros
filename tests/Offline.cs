// The browser and network in HubChecks are test doubles.
static class Offline
{
    public static void Main()
    {
        Regression.Main();
        HubChecks.Main();
    }
}
