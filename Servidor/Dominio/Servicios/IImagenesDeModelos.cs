namespace Servidor.Dominio.Servicios;

// Puerto para quitar la imagen de un modelo en dos pasos, coordinados con la baja en la base. La
// imagen primero se aparta (deja de estar disponible pero no se pierde) y, según cómo termine la
// transacción, se descarta o se restaura. El dominio no sabe dónde se guardan las imágenes.
public interface IImagenesDeModelos
{
    // Si no se puede apartar, lanza y la baja no ocurre: un modelo no se borra dejando su imagen (SR3).
    void Apartar(string nombreArchivo);

    // La baja quedó confirmada en la base. Devuelve false y registra si queda limpieza pendiente;
    // el .baja se conserva para la reconciliación. No revierte el DELETE.
    bool Descartar(string nombreArchivo);

    // Intenta recuperar la imagen sin sobrescribir el original. Devuelve false y registra si la
    // recuperación queda pendiente o hay conflicto. Nunca oculta la excepción SQL original.
    bool Restaurar(string nombreArchivo);

    // Al arrancar, con la base como fuente de verdad: borra lo que ningún modelo usa (temporales,
    // huérfanas) y resuelve las bajas interrumpidas según el modelo siga existiendo o no.
    void Reconciliar(IReadOnlySet<string> imagenesEnUso);
}
