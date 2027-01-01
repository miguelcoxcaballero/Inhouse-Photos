final _events = <String>{};
void startupEvent(String name) {
  if (_events.add(name)) print('IH_CLOCK '+DateTime.now().millisecondsSinceEpoch.toString()+' '+name);
}
