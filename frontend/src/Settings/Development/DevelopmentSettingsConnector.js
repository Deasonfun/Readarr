import PropTypes from 'prop-types';
import React, { Component } from 'react';
import { connect } from 'react-redux';
import { createSelector } from 'reselect';
import { clearPendingChanges } from 'Store/Actions/baseActions';
import { fetchDevelopmentSettings, saveDevelopmentSettings, setDevelopmentSettingsValue } from 'Store/Actions/settingsActions';
import createSettingsSectionSelector from 'Store/Selectors/createSettingsSectionSelector';
import createAjaxRequest from 'Utilities/createAjaxRequest';
import DevelopmentSettings from './DevelopmentSettings';

const SECTION = 'development';

function createMapStateToProps() {
  return createSelector(
    (state) => state.settings.advancedSettings,
    createSettingsSectionSelector(SECTION),
    (advancedSettings, sectionSettings) => {
      return {
        advancedSettings,
        ...sectionSettings
      };
    }
  );
}

const mapDispatchToProps = {
  setDevelopmentSettingsValue,
  saveDevelopmentSettings,
  fetchDevelopmentSettings,
  clearPendingChanges
};

class DevelopmentSettingsConnector extends Component {

  //
  // Lifecycle

  constructor(props, context) {
    super(props, context);

    this.state = {
      isTesting: false,
      testResult: null
    };

    this._testRequest = null;
  }

  componentDidMount() {
    this.props.fetchDevelopmentSettings();
  }

  componentWillUnmount() {
    this.props.clearPendingChanges({ section: `settings.${SECTION}` });

    if (this._testRequest) {
      this._testRequest.abortRequest();
      this._testRequest = null;
    }
  }

  //
  // Listeners

  onInputChange = ({ name, value }) => {
    this.props.setDevelopmentSettingsValue({ name, value });
  };

  onSavePress = () => {
    this.props.saveDevelopmentSettings();
  };

  onTestPress = () => {
    if (this._testRequest) {
      this._testRequest.abortRequest();
    }

    this.setState({ isTesting: true, testResult: null });

    this._testRequest = createAjaxRequest({
      url: '/config/development/test',
      method: 'POST',
      dataType: 'json'
    });

    this._testRequest.request.done((data) => {
      this._testRequest = null;
      this.setState({ isTesting: false, testResult: data });
    });

    this._testRequest.request.fail((xhr) => {
      this._testRequest = null;

      const message = xhr && xhr.responseJSON && xhr.responseJSON.message ?
        xhr.responseJSON.message :
        'The connection test did not complete';

      this.setState({
        isTesting: false,
        testResult: { ok: false, message }
      });
    });
  };

  //
  // Render

  render() {
    return (
      <DevelopmentSettings
        {...this.props}
        {...this.state}
        onInputChange={this.onInputChange}
        onSavePress={this.onSavePress}
        onTestPress={this.onTestPress}
      />
    );
  }
}

DevelopmentSettingsConnector.propTypes = {
  setDevelopmentSettingsValue: PropTypes.func.isRequired,
  saveDevelopmentSettings: PropTypes.func.isRequired,
  fetchDevelopmentSettings: PropTypes.func.isRequired,
  clearPendingChanges: PropTypes.func.isRequired
};

export default connect(createMapStateToProps, mapDispatchToProps)(DevelopmentSettingsConnector);
