using System.Text;

// Servidor de comprobantes (SC): consume venta.registrada de la work queue comprobantes.ventas y
// genera un comprobante por venta; se escala con --scale (§10.5). Por ahora solo arranca el host;
// el consumidor y el generador se suman en el día 2 del plan.
Console.OutputEncoding = Encoding.UTF8;

IHost host = Host.CreateApplicationBuilder(args).Build();
await host.RunAsync();
