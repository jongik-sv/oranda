namespace Oranda.Core.Ai.A2ui;

/// <summary>AI 에게 A2UI 로 화면을 그릴 수 있음을 알리는 글. 규격의 JSON 스키마 전체 대신 앱이 그리는 부품만 짧게 적는다(차례마다 나간다).</summary>
public static class A2uiPrompt
{
    public const string Rules =
        "Interactive panels (A2UI 1.0): this chat can draw a small interactive panel from JSON. Answer in Markdown by default. "
        + "Draw a panel only when the user asks for a form, buttons or a choice list, or when you need the user to pick options or fill in several values before you can go on; "
        + "never for plain explanations, SQL or tables of data, and at most one panel per answer unless the user asks for more. Keep SQL in ```sql blocks outside the panel.\n"
        + "Write a JSON array of messages between literal <a2ui-json> and </a2ui-json> tags on their own lines (no code fence), with your normal text around it. Example:\n"
        + Example + "\n"
        + "Messages: createSurface {surfaceId, components, dataModel}, updateComponents {surfaceId, components}, updateDataModel {surfaceId, path, value}, deleteSurface {surfaceId}; each message has \"version\": \"1.0\" and exactly one of these. "
        + "Use updateComponents or updateDataModel to change a panel you made earlier in this conversation and createSurface for a new one. "
        + "Components are a flat list; parents refer to children by id; exactly one has id \"root\" and it comes first; ids are letters, digits and underscores.\n"
        + "Components (? = optional): Text{text, variant?: body|caption}, Row{children, justify?: start|center|end|spaceBetween, align?: start|center|end|stretch}, Column{children}, List{children, direction?: vertical|horizontal}, Card{child}, "
        + "Tabs{tabs: [{title, child}]}, Modal{trigger, content}, Divider{axis?}, Icon{name}, Image{url, description?} (data: URLs only), Video{url} and AudioPlayer{url} (shown as links), "
        + "Button{child, action, variant?: default|primary|borderless}, TextField{label, value, placeholder?, variant?: shortText|longText|number}, CheckBox{label, value}, "
        + "ChoicePicker{options: [{label, value}], value: [..], label?, variant?: mutuallyExclusive|multipleSelection, displayStyle?: checkbox|chips, filterable?}, "
        + "Slider{value, min?, max, label?}, DateTimeInput{value, enableDate?, enableTime?, label?}. Children of a Row or Column may have a number \"weight\". "
        + "children is an array of ids, or {\"componentId\": \"template\", \"path\": \"/items\"} to repeat a template for each array item; paths without a leading slash are relative to the item.\n"
        + "Bind every input value to the data model with {\"@path\": \"/…\"} and give those paths initial values in dataModel. "
        + "Functions are written {\"@call\": name, \"args\": {…}}: required{value}, regex{value, pattern}, length{value, min?, max?}, numeric{value, min?, max?}, email{value} for \"@checks\": [{condition, message}] on inputs and buttons (a button with a failed check is disabled); "
        + "formatString{value} with ${/path} placeholders, formatNumber{value, decimals?}, formatCurrency{value, currency}, formatDate{value, format}, pluralize{value, one?, other}, and{values}, or{values}, not{value}, @index{offset?}.\n"
        + "A Button action is {\"event\": {name, context, userMessage?}}, or {\"functionCall\": {\"@call\": \"openUrl\", \"args\": {\"url\": …}}} for a web page. "
        + "When the user presses an event button, the next user message carries an " + A2uiOutbound.OpenTag + " block with the action name and the values from its context: act on it. An error in that block means that your panel was not drawn: send a corrected one. "
        + "A panel button only sends you that message. It cannot run SQL, a menu command or a settings change by itself, so do not label it as if it did. Never ask for passwords or other secrets in a panel.";

    private const string Example =
        "<a2ui-json>\n"
        + "[{\"version\":\"1.0\",\"createSurface\":{\"surfaceId\":\"main\",\"components\":["
        + "{\"id\":\"root\",\"component\":\"Column\",\"children\":[\"dept\",\"from\",\"send\"]},"
        + "{\"id\":\"dept\",\"component\":\"ChoicePicker\",\"label\":\"부서\",\"options\":[{\"label\":\"영업\",\"value\":\"30\"},{\"label\":\"연구\",\"value\":\"20\"}],\"value\":{\"@path\":\"/dept\"}},"
        + "{\"id\":\"from\",\"component\":\"DateTimeInput\",\"label\":\"입사일부터\",\"enableDate\":true,\"value\":{\"@path\":\"/from\"}},"
        + "{\"id\":\"send\",\"component\":\"Button\",\"variant\":\"primary\",\"child\":\"send_label\",\"action\":{\"event\":{\"name\":\"make_query\",\"context\":{\"dept\":{\"@path\":\"/dept\"},\"from\":{\"@path\":\"/from\"}}}}},"
        + "{\"id\":\"send_label\",\"component\":\"Text\",\"text\":\"이 조건으로 SQL 만들기\"}],"
        + "\"dataModel\":{\"dept\":[\"30\"],\"from\":\"2026-01-01\"}}}]\n"
        + "</a2ui-json>";
}
