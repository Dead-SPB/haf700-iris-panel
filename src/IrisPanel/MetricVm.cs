using System.ComponentModel;
using System.Globalization;
using IrisPanel.Sensors.Live;

namespace IrisPanel.App;

/// <summary>
/// Модель одной карточки метрики в окне (вид донора: заголовок / крупное значение / полоса / мин-макс).
/// Значение может отсутствовать — тогда показываем «—», а полоса обнуляется: пустой датчик не должен
/// выглядеть как ноль.
/// Подписи карточки — на языке интерфейса: они связаны с данными, поэтому `Loc.Apply` их не трогает
/// (присвоение Text у связанного TextBlock снимает привязку). Язык меняется здесь же, по событию
/// `Loc.Changed` — иначе в английском окне под карточками оставалось «нет данных»
/// (скриншот человека 18.12 17:12).
/// </summary>
public sealed class MetricVm : INotifyPropertyChanged
{
    private readonly MetricCard _card;
    private double? _last;
    private (double Min, double Max, int Count)? _extrema;
    private string _valueText = "—";
    private string _rangeText = "";
    private double _percent;

    public MetricVm(MetricCard card)
    {
        _card = card;
        Loc.Changed += ReRender;
        ReRender();
    }

    public MetricCard Card => _card;

    public string Title => _card.Title;
    public string ValueText { get => _valueText; private set { _valueText = value; Raise(nameof(ValueText)); } }
    public string RangeText { get => _rangeText; private set { _rangeText = value; Raise(nameof(RangeText)); } }
    public double Percent { get => _percent; private set { _percent = value; Raise(nameof(Percent)); } }

    public void SetCurrent(double? value)
    {
        _last = value;
        ReRender();
    }

    /// <summary>Мин/макс/число отсчётов (null — данных ещё нет). Формат строки выбирает язык окна.</summary>
    public void SetRange((double Min, double Max, int Count)? extrema)
    {
        _extrema = extrema;
        ReRender();
    }

    private void ReRender()
    {
        if (_last is null)
        {
            ValueText = "—";
            Percent = 0;
        }
        else
        {
            var v = _last.Value;
            // единицу переводим только если она есть в таблице: «°C» и «%» одинаковы во всех языках,
            // а « об/мин» обязан стать «RPM»
            var unit = Loc.Tr(_card.Unit.Trim());
            var suffix = unit == _card.Unit.Trim() ? _card.Unit : " " + unit;
            ValueText = v.ToString(_card.Format, CultureInfo.InvariantCulture) + suffix;
            Percent = _card.Maximum <= 0 ? 0 : Math.Clamp(v / _card.Maximum * 100.0, 0, 100);
        }

        RangeText = _extrema is null
            ? Loc.Tr("нет данных")
            : Loc.T("мин {0} / макс {1} · отсчётов {2}",
                    _extrema.Value.Min.ToString(_card.Format, CultureInfo.InvariantCulture),
                    _extrema.Value.Max.ToString(_card.Format, CultureInfo.InvariantCulture),
                    _extrema.Value.Count);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
