#if USB_MOUSE_PROBE
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;
using Windows.Storage.Streams;

namespace UwpOsu;

/// <summary>
/// Opt-in experiment: can this app read a USB mouse directly on the console? It enumerates HID mice (usage page 0x01, usage 0x02),
/// tries to open the first one and logs the first few input reports to status.txt. It does not move the osu! cursor.
///
/// Compiled only with -p:UsbMouseProbe=true, and it needs the "humaninterfacedevice" capability in the manifest, which
/// package-uwp.ps1 -UsbProbe adds when it packs. Expect it to fail: Windows normally keeps mice for itself, and Xbox may block it too.
/// The log tells you which step failed (nothing enumerated, open returned null, or an exception).
/// </summary>
public sealed class UsbMouseProbe
{
    private readonly Action<string> log;
    private HidDevice? device;
    private int reports;

    public UsbMouseProbe(Action<string> log) => this.log = log;

    public void Start() => _ = probeAsync();

    private async Task probeAsync()
    {
        try
        {
            var found = await DeviceInformation.FindAllAsync(HidDevice.GetDeviceSelector(0x01, 0x02));
            log($"usb mouse probe: {found.Count} HID mouse device(s) enumerated");

            foreach (var info in found)
            {
                log($"usb mouse probe: found '{info.Name}' enabled={info.IsEnabled}");

                try
                {
                    var hid = await HidDevice.FromIdAsync(info.Id, FileAccessMode.Read);

                    if (hid == null)
                    {
                        log($"usb mouse probe: open returned null, access status {DeviceAccessInformation.CreateFromId(info.Id).CurrentStatus}");
                        continue;
                    }

                    log($"usb mouse probe: opened vendor 0x{hid.VendorId:X4} product 0x{hid.ProductId:X4}, waiting for input reports");
                    hid.InputReportReceived += onReport;
                    device = hid;
                    return;
                }
                catch (Exception e)
                {
                    log("usb mouse probe: open failed: " + e.Message);
                }
            }
        }
        catch (Exception e)
        {
            log("usb mouse probe failed: " + e.Message);
        }
    }

    private void onReport(HidDevice sender, HidInputReportReceivedEventArgs args)
    {
        int n = Interlocked.Increment(ref reports);

        // The first reports show the layout; after that only an occasional line so status.txt stays small.
        if (n > 20 && n % 1000 != 0) return;

        try
        {
            var buffer = args.Report.Data;
            var bytes = new byte[buffer.Length];
            DataReader.FromBuffer(buffer).ReadBytes(bytes);
            log($"usb mouse probe: report #{n} id={args.Report.Id} bytes={BitConverter.ToString(bytes)}");
        }
        catch (Exception e)
        {
            log("usb mouse probe: report read failed: " + e.Message);
        }
    }
}
#endif
